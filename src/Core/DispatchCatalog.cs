using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace HarnessBridge;

public sealed record ChatTarget(string Agent,string? ConversationId=null,bool Dedicated=false,string Host="antigravity",int Slot=0);
public sealed record DraftContent(string Project,string Coordinator,string Plan,string Context,WorkItem[] Tasks,ChatTarget[] Targets,string? Workspace=null,DivisionPreview? Division=null,string CoordinatorHost="codex",bool PublishedBoard=false,string? WorkspaceAccess=null,string? ReasoningEffort=null,string? Model=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PiCoordinatorSession { get; init; }
}
public sealed record ExecuteDraftArguments(string DraftId,int Revision);
public sealed record ExecuteDraftCall(string Tool,ExecuteDraftArguments Arguments);
public sealed record PlanProposal(string DraftId,int Revision,string State,DraftContent Content)
{
    public string RunProject => Content.PublishedBoard ? Content.Project : "HB-" + DraftId;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ExecuteDraftCall? AfterConfirmation => State=="draft"
        ? new(PlanDispatch.ExecuteTool,new(DraftId,Revision)) : null;
}
public sealed record DesktopVisibility(bool WorkspaceRequested,bool ChatRequested,string? Issue);
public sealed record StartPermissionDenial(string Server,DateTimeOffset At,int HostStep);
public sealed record ChatDelivery(string Agent,string? ConversationId,string State,int Attempts,string? Detail,string? CreatedTitle=null,
    string Host="antigravity",string? WaitingForDraft=null)
{
    public string Mode => Host=="pi" && Pi is not null ? "pi_extension" : HarnessHost.Describe(Host).NativeChatWake?"native_chat":"mcp_listen";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PiRoute? Pi { get; init; }
    public string? CodexChatUrl => Host=="codex" && Guid.TryParse(ConversationId,out var id)?"codex://threads/"+id.ToString("D"):null;
    public bool TurnInterrupted { get; init; }
    public DateTimeOffset? SentAt { get; init; }
    public DesktopVisibility? Desktop { get; init; }
    public string? ReportedEffort { get; init; }
    public string? ReportedModel { get; init; }
    public StartPermissionDenial? StartDenied { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GrokDesktopObservation? GrokDesktop { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GrokStandbyChat { get; init; }
}
public sealed record OwnerSubmission(string TaskId,string Owner,string ExpectedHost,string State,
    string? SubmittedBy,string? SubmittedFrom,long? CompletionEvent);
public sealed record OriginalHandoff(List<OwnerSubmission> Tasks,string[] AdditionalTaskIds)
{
    public List<OwnerSubmission> AdditionalSubmissions { get; init; }=[];
    public bool AllSubmittedByOwners => Tasks.Count>0 && Tasks.Concat(AdditionalSubmissions).All(t=>t.State=="done" && t.CompletionEvent.HasValue &&
        t.SubmittedBy==t.Owner && t.SubmittedFrom==t.ExpectedHost);
}
public sealed record PlanProgress(string DraftId,int Revision,string RunProject,string State,bool SidecarOnline,List<ChatDelivery> Deliveries,DraftContent? Proposal=null,List<WorkStatus>? Tasks=null,List<ContinuationReceipt>? Continuations=null,OriginalHandoff? OriginalHandoff=null,RunActivity? Activity=null,DivisionPreview? Division=null,string? Project=null,string? Workspace=null,string? Coordinator=null)
{
    public ProgressDisplay? Display { get; init; }
    public string? CoordinatorConversationId { get; init; }
    public string? CoordinatorHost { get; init; }
    public ChatProgress Chat => ChatProgress.For(this);
    public string? ReasoningEffort { get; init; }
    public string? Model { get; init; }
    public string? CodexProjectUrl => Workspace is {} folder && Path.IsPathFullyQualified(folder) &&
        (Deliveries.Any(d=>d.Host=="codex") || Proposal?.Targets.Any(t=>t.Host=="codex")==true) ? CodexDispatch.WorkspaceLink(folder).AbsoluteUri : null;
}
public sealed record WorkspaceRun(string DraftId,string Project,int Revision,string State,DateTimeOffset Created);
public sealed record ConfirmedPlan(string Member,PlanProgress Progress,string? Desktop);
internal sealed record WakeJob(string Ticket,string DraftId,string Agent,string Chat,bool Continuation=false,long? Signal=null);

internal sealed partial class DispatchCatalog : SqliteStore
{
    private readonly string root;
    internal static string FileName(string origin) => origin switch
    {
        "codex" => "dispatch.sqlite",
        "antigravity" => "dispatch-from-antigravity.sqlite",
        _ => throw new ArgumentException("该宿主不能发起桌面派工。")
    };
    internal string Origin { get; }
    internal string Peer => Origin=="codex" ? "antigravity" : "codex";
    internal DispatchCatalog(string dataRoot,bool readOnly=false,string origin="codex") : base(dataRoot,FileName(origin),readOnly)
    {
        root = dataRoot;
        Origin = origin;
        if (readOnly) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS drafts(id TEXT PRIMARY KEY, revision INTEGER NOT NULL, state TEXT NOT NULL,
                spec TEXT NOT NULL, created INTEGER NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS adopted_project ON drafts(json_extract(spec,'$.Project'))
                WHERE json_extract(spec,'$.PublishedBoard')=1;
            CREATE TABLE IF NOT EXISTS bindings(project TEXT NOT NULL, agent TEXT NOT NULL, chat TEXT NOT NULL,
                PRIMARY KEY(project,agent));
            CREATE TABLE IF NOT EXISTS wakes(ticket TEXT PRIMARY KEY, draft TEXT NOT NULL REFERENCES drafts(id), agent TEXT NOT NULL,
                chat TEXT NOT NULL, state TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0, touched INTEGER NOT NULL, detail TEXT,
                UNIQUE(draft,agent));
            CREATE INDEX IF NOT EXISTS wakes_work ON wakes(state,chat);
            CREATE TABLE IF NOT EXISTS idle_chats(chat TEXT PRIMARY KEY,observed INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS sidecar(id INTEGER PRIMARY KEY CHECK(id=1), beat INTEGER NOT NULL, last_launch INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS workspace_bindings(workspace TEXT NOT NULL, agent TEXT NOT NULL, destination TEXT NOT NULL,
                PRIMARY KEY(workspace,agent));
            CREATE TABLE IF NOT EXISTS observed_chats(workspace TEXT NOT NULL, chat TEXT NOT NULL, seen INTEGER NOT NULL,
                PRIMARY KEY(workspace,chat));
            CREATE TABLE IF NOT EXISTS chat_workspace_reports(chat TEXT PRIMARY KEY,paths TEXT NOT NULL,seen INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS dedicated_chats(destination TEXT PRIMARY KEY, chat TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS draft_routes(draft TEXT NOT NULL REFERENCES drafts(id), agent TEXT NOT NULL,
                destination TEXT NOT NULL, PRIMARY KEY(draft,agent));
            CREATE INDEX IF NOT EXISTS draft_routes_destination ON draft_routes(destination);
            CREATE TABLE IF NOT EXISTS continuations(ticket TEXT NOT NULL REFERENCES wakes(ticket), task TEXT NOT NULL,
                signal INTEGER NOT NULL, due INTEGER NOT NULL, state TEXT NOT NULL, detail TEXT,
                PRIMARY KEY(ticket,task,signal));
            CREATE UNIQUE INDEX IF NOT EXISTS continuation_in_flight ON continuations(ticket) WHERE state IN ('queued','sending');
            CREATE TABLE IF NOT EXISTS codex_queue_notices(ticket TEXT PRIMARY KEY REFERENCES wakes(ticket),signal INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS codex_reasoning(ticket TEXT PRIMARY KEY REFERENCES wakes(ticket),effort TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS codex_models(ticket TEXT PRIMARY KEY REFERENCES wakes(ticket),model TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS workspace_inference(workspace TEXT PRIMARY KEY,model TEXT,effort TEXT);
            CREATE TABLE IF NOT EXISTS coordinator_returns(draft TEXT PRIMARY KEY REFERENCES drafts(id),chat TEXT NOT NULL,
                idle INTEGER NOT NULL DEFAULT 0,signal INTEGER NOT NULL DEFAULT 0,state TEXT NOT NULL DEFAULT 'waiting',due INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS final_return_due(draft TEXT PRIMARY KEY REFERENCES drafts(id),due INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS progress_pages(draft TEXT PRIMARY KEY,final INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS progress_events(id INTEGER PRIMARY KEY,draft TEXT NOT NULL,agent TEXT NOT NULL,
                state TEXT NOT NULL,detail TEXT,at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS progress_by_draft ON progress_events(draft,id);
            CREATE TRIGGER IF NOT EXISTS progress_insert AFTER INSERT ON wakes BEGIN
                INSERT INTO progress_events(draft,agent,state,detail,at) VALUES(new.draft,new.agent,new.state,new.detail,CAST(unixepoch('subsec')*1000 AS INTEGER));
            END;
            CREATE TRIGGER IF NOT EXISTS progress_change AFTER UPDATE OF state,detail ON wakes
            WHEN (new.state!=old.state OR new.detail IS NOT old.detail) AND new.state!='sending' BEGIN
                INSERT INTO progress_events(draft,agent,state,detail,at)
                SELECT new.draft,new.agent,new.state,new.detail,CAST(unixepoch('subsec')*1000 AS INTEGER)
                WHERE NOT EXISTS(SELECT 1 FROM (SELECT state,detail FROM progress_events WHERE draft=new.draft AND agent=new.agent ORDER BY id DESC LIMIT 1)
                    WHERE state=new.state AND detail IS new.detail);
            END;
            CREATE TABLE IF NOT EXISTS coordinator_alerts(draft TEXT PRIMARY KEY,signature TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS run_workspace_access(draft TEXT PRIMARY KEY REFERENCES drafts(id),workspace TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS workspace_notices(draft TEXT PRIMARY KEY REFERENCES drafts(id),sent INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS sandbox_receipts(draft TEXT PRIMARY KEY REFERENCES drafts(id),chat TEXT NOT NULL,policy TEXT NOT NULL,at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS turn_interruptions(ticket TEXT PRIMARY KEY REFERENCES wakes(ticket),detail TEXT NOT NULL,at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS start_denials(ticket TEXT PRIMARY KEY REFERENCES wakes(ticket),attempt INTEGER NOT NULL,
                server TEXT NOT NULL,at INTEGER NOT NULL,host_step INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS desktop_links(ticket TEXT NOT NULL REFERENCES wakes(ticket),kind TEXT NOT NULL,
                requested INTEGER NOT NULL,issue TEXT,PRIMARY KEY(ticket,kind));
            """;
        cmd.ExecuteNonQuery();
        using var migration=db.BeginTransaction();
        if (Scalar(migration,"SELECT 1 FROM pragma_table_info('drafts') WHERE name='workspace'") is null)
            Execute(migration,"ALTER TABLE drafts ADD COLUMN workspace TEXT");
        if (Scalar(migration,"SELECT 1 FROM pragma_table_info('continuations') WHERE name='attempts'") is null)
        {
            Execute(migration,"ALTER TABLE continuations ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0");
            // The previous version did not count attempts. Preserve its already-sent reminders.
            Execute(migration,"UPDATE continuations SET attempts=2 WHERE state IN ('sent','uncertain')");
        }
        Execute(migration,"CREATE INDEX IF NOT EXISTS drafts_workspace ON drafts(workspace,created)");
        migration.Commit();
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal bool CheckManagedJoin(string id,string agent,string host,PiConnection? pi=null) => InTransaction(tx =>
    {
        if (Scalar(tx,"SELECT 1 FROM drafts WHERE id=$p0",id) is null) return false;
        var draft=ReadDraft(tx,id);
        if (draft.Content.PublishedBoard) return false;
        if (draft.State is "draft" or "approved") throw new InvalidOperationException("工作项尚未发布，成员需等待确认派工完成。");
        string? expected=agent==draft.Content.Coordinator ? draft.Content.CoordinatorHost : draft.Content.Targets.FirstOrDefault(t=>t.Agent==agent)?.Host;
        if (expected is not null && expected!=host) throw new InvalidOperationException("这个成员已在批准的计划中绑定到其他宿主。");
        if (host=="pi" && !MatchesPi(draft,agent,pi))
            throw new InvalidOperationException("请由本工程绑定的 Pi 会话处理该任务。");
        return true;
    },true);

    internal List<(string Draft,string Agent)> Offers(string folder,string host,string? agent) => InTransaction(tx=>Select(tx,"""
        SELECT d.id,w.agent FROM wakes w JOIN drafts d ON d.id=w.draft
        WHERE d.workspace=$p0 AND d.state='running' AND w.chat=('mcp:' || $p1 || ':' || w.agent)
          AND w.state IN ('awaiting_join','started') AND ($p2 IS NULL OR w.agent=$p2)
        ORDER BY d.created,w.rowid
        """,r=>(r.GetString(0),r.GetString(1)),FolderKey(folder),host,agent),true);

    internal void JoinedOffer(string id,string agent) => InTransaction(tx=>Execute(tx,
        "UPDATE wakes SET state='started',touched=$p2 WHERE draft=$p0 AND agent=$p1 AND state='awaiting_join'",id,agent,Now));
    private static string Id(string? id)
    {
        if (!Guid.TryParseExact(id,"N",out var guid)) throw new ArgumentException("无效的草案或启动票据编号。");
        return guid.ToString("N");
    }
    internal static string Conversation(string value)
    {
        string candidate = value.Trim();
        if (Uri.TryCreate(candidate,UriKind.Absolute,out var uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
        {
            var path = uri.AbsolutePath.Trim('/').Split('/');
            if (path.Length == 2 && path[0] == "c") candidate = path[1];
        }
        else if (uri?.Scheme=="codex" && uri.Host=="threads") candidate=uri.AbsolutePath.Trim('/');
        if (!Guid.TryParseExact(candidate,"D",out var chat) || chat == Guid.Empty)
            throw new ArgumentException("请提供目标聊天的完整 UUID 或宿主聊天链接。");
        return chat.ToString("D");
    }

    private static PlanProposal ReadDraft(SqliteTransaction tx,string id)
    {
        string canonical=Id(id);
        return Select(tx,"SELECT revision,state,spec FROM drafts WHERE id=$p0",r => new PlanProposal(canonical,r.GetInt32(0),
            r.GetString(1),JsonSerializer.Deserialize<DraftContent>(r.GetString(2))!),canonical).SingleOrDefault()
            ?? throw new ArgumentException("找不到此草案。");
    }
    internal PlanProposal ReadDraft(string id) => InTransaction(tx => ReadDraft(tx,id),true);

    internal static string? NormalizeEffort(string value)
    {
        string effort=value.Trim().ToLowerInvariant();
        if (effort=="inherit") return null;
        if (effort.Length is 0 or >64 || !effort.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("请填写模型提供的思考深度档位，或使用 inherit。");
        return effort;
    }

    internal void ReportSettings(string ticket,string? model,string? effort) => InTransaction(tx=>
    {
        if (model is null) Execute(tx,"DELETE FROM codex_models WHERE ticket=$p0",ticket);
        else Execute(tx,"INSERT OR REPLACE INTO codex_models(ticket,model) VALUES($p0,$p1)",ticket,model);
        return effort is null ? Execute(tx,"DELETE FROM codex_reasoning WHERE ticket=$p0",ticket)
            : Execute(tx,"INSERT OR REPLACE INTO codex_reasoning(ticket,effort) VALUES($p0,$p1)",ticket,effort);
    });

    internal PlanProposal SaveDraft(string project,string coordinator,string plan,string context,WorkItem[] tasks,
        ChatTarget[]? targets,string? draftId,int? baseRevision,string? workspace=null,DivisionPreview? division=null,List<WorkspaceChat>? codexChats=null,bool publishedBoard=false,string? workspaceAccess=null,string? reasoningEffort=null,string? model=null,PiConnection? pi=null)
    {
        project = ProjectStore.Name(project);
        coordinator = ProjectStore.Name(coordinator);
        ProjectStore.Body(plan); ProjectStore.Body(context);
        var validated = ProjectStore.ValidateTasks(tasks);
        var workers = validated.Select(t => t.Assignee).Where(a => a != coordinator).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (workers.Length == 0) throw new ArgumentException("计划中至少需要一项交给远端成员的工作。");
        var provided = new Dictionary<string,ChatTarget>(StringComparer.Ordinal);
        foreach (var t in targets ?? [])
        {
            if (t is null || !workers.Contains(t.Agent,StringComparer.Ordinal))
                throw new ArgumentException("每个目标必须对应计划中唯一的远端负责人。");
            var host=HarnessHost.Describe(t.Host);
            if (host.Id==Origin || (pi is not null && host.Id=="pi"))
                throw new ArgumentException("同一计划请选择一个对端桌面宿主。");
            if (host.NativeChatWake ? t.Dedicated == (t.ConversationId is not null) : t.Dedicated || (host.Id!="pi" && t.ConversationId is not null))
                throw new ArgumentException("原生派工需指定聊天或专用对话。仅 MCP 的成员使用 host 和 agent 加入。");
            if (t.Slot<0 || (t.Slot>0 && !t.Dedicated)) throw new ArgumentException("无效的专用对话序号。");
            var target=t.ConversationId is null ? t : t with { ConversationId=host.Id=="pi"?PiSessions.ChatId(t.ConversationId):Conversation(t.ConversationId) };
            if (host.Id=="codex" && target.ConversationId is { } id && codexChats?.Any(c=>c.ConversationId==id)!=true)
                throw new ArgumentException("指定的 Codex 聊天不属于当前工程的活动聊天。");
            if (!provided.TryAdd(t.Agent,target)) throw new ArgumentException("同一成员有多个目标。");
        }
        if ((draftId is null) != (baseRevision is null)) throw new ArgumentException("修订时请同时提供 draftId 和 baseRevision。");
        return InTransaction(tx =>
        {
            var prior = draftId is null ? null : ReadDraft(tx,draftId);
            if (prior is not null && prior.Content.PiCoordinatorSession!=pi?.Chat)
                throw new InvalidOperationException("请在最初发起派工的会话中修订计划。");
            if (publishedBoard && Scalar(tx,"SELECT id FROM drafts WHERE json_extract(spec,'$.PublishedBoard')=1 AND json_extract(spec,'$.Project')=$p0",project) is string existing)
            {
                var saved=ReadDraft(tx,existing);
                if (model is not null && InferenceSettings.NormalizeModel(model)!=saved.Content.Model)
                    throw new InvalidOperationException("已确认的派工使用原模型，重试时请沿用该设置。");
                if (reasoningEffort is not null && NormalizeEffort(reasoningEffort)!=saved.Content.ReasoningEffort)
                    throw new InvalidOperationException("这个工程已有确认的思考深度，不能通过重复执行变更。");
                if (!CodexAppServer.SameFolder(saved.Content.Workspace,workspace!) || saved.Content.Coordinator!=coordinator ||
                    saved.Content.Plan!=plan || saved.Content.Context!=context ||
                    JsonSerializer.Serialize(saved.Content.Tasks)!=JsonSerializer.Serialize(validated))
                    throw new InvalidOperationException("原项目已有不同的派工记录，请核对其工作目录和已发布的分工。");
                return saved;
            }
            if (prior is not null && (prior.State != "draft" || prior.Content.Project != project || prior.Content.Coordinator != coordinator))
                throw new InvalidOperationException("只有同一项目、同一负责人的待确认草案可以修订。");
            string? folder=workspace is null ? prior?.Content.Workspace : Folder(workspace);
            if (pi is not null && !CodexAppServer.SameFolder(folder,pi.Workspace))
                throw new ArgumentException("Pi 会话只能在当前工程目录发起协作。");
            if (prior?.Content.Workspace is { } previous && !StringComparer.OrdinalIgnoreCase.Equals(previous,folder))
                throw new ArgumentException("这份草案已绑定到另一个工作目录。");
            var pinned = workers.Select(agent => provided.GetValueOrDefault(agent)
                ?? prior?.Content.Targets.FirstOrDefault(t => t.Agent == agent)
                ?? ResolveTarget(tx,project,folder,agent,workers.Length==1,codexChats).Target)
                .Select(t=>t.Host!="pi"?t:Directory.Exists(folder)?PiSessions.Target(root,folder!,t.Agent,t.ConversationId).Target
                    :throw new ArgumentException("Pi 派工需要已存在的工程绝对目录 workspace。")).ToArray();
            if (pinned.Where(t=>t.Host=="pi").GroupBy(t=>t.ConversationId).Any(g=>g.Count()>1))
                throw new ArgumentException("同一 Pi 会话不能兼任同一计划中的多个角色。");
            if (codexChats is not null && pinned.Any(t=>t.Host=="codex" && t.ConversationId is { } id && !codexChats.Any(c=>c.ConversationId==id)))
                throw new ArgumentException("草案中的 Codex 聊天已归档或移出此工程，请重新预览目标。");
            if (pinned.Select(t => KnownDestination(tx,Destination(t,folder))).Distinct().Count() != pinned.Length)
                throw new ArgumentException("同一轮计划里的不同成员应使用不同对话。");
            string sharedContext=!publishedBoard && folder is not null && !context.Contains(folder,StringComparison.OrdinalIgnoreCase)
                ? ProjectStore.Body($"工程工作目录 {folder}\n\n{context}") : context;
            if (prior?.Content.Division is { } approvedDivision && division is null)
            {
                if (JsonSerializer.Serialize(prior.Content.Tasks)!=JsonSerializer.Serialize(validated))
                    throw new ArgumentException("修订这份结构化计划时请提交完整的负责人、产物和依赖。");
                division=approvedDivision;
            }
            workspaceAccess??=prior?.Content.WorkspaceAccess;
            if (workspaceAccess is not (null or "host-default" or "workspace-write") ||
                (workspaceAccess=="workspace-write" && (Origin!="antigravity" || folder is null || pinned.All(t=>t.Host!="codex"))))
                throw new ArgumentException("workspaceAccess 可取 host-default，或给明确指定工程目录的 Codex 分工使用 workspace-write。");
            bool targetsCodex=pinned.Any(t=>t.Host=="codex");
            bool piOnly=pinned.All(t=>t.Host=="pi");
            var defaults=prior is not null ? new InferenceSettings(prior.Content.Model,prior.Content.ReasoningEffort)
                : targetsCodex && folder is not null ? WorkspaceSettings(tx,folder)
                : piOnly && folder is not null ? PiSessions.Settings(root,folder) : InferenceSettings.Inherit;
            string? effort=reasoningEffort is null?defaults.Effort:NormalizeEffort(reasoningEffort);
            string? chosenModel=model is null?defaults.Model:InferenceSettings.NormalizeModel(model);
            if (!targetsCodex && !piOnly && (effort is not null || chosenModel is not null))
                throw new ArgumentException("此宿主沿用原聊天设置。模型和推理深度可指定给 Codex 或仅派给 Pi 的计划。");
            if (piOnly && chosenModel is not null && (!chosenModel.Contains('/') || chosenModel.StartsWith('/') || chosenModel.EndsWith('/')))
                throw new ArgumentException("Pi 模型需要提供商/模型编号，例如 provider/model。");
            var content = new DraftContent(project,coordinator,plan,sharedContext,validated,pinned,folder,division,pi is null?Origin:"pi",publishedBoard,workspaceAccess,effort,chosenModel)
                { PiCoordinatorSession=pi?.Chat };
            string serialized = JsonSerializer.Serialize(content);
            if (prior is not null)
            {
                if (JsonSerializer.Serialize(prior.Content) == serialized) return prior;
                if (baseRevision != prior.Revision) throw new InvalidOperationException("草案已有新版本，请读取或重新审阅最新计划。");
            }
            string id = prior?.DraftId ?? Guid.NewGuid().ToString("N");
            int revision = (prior?.Revision ?? 0) + 1;
            Execute(tx,"""
                INSERT INTO drafts(id,revision,state,spec,created,workspace) VALUES($p0,$p1,'draft',$p2,$p3,$p4)
                ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,spec=excluded.spec,workspace=excluded.workspace
                """,id,revision,serialized,Now,folder is null?null:FolderKey(folder));
            Execute(tx,"DELETE FROM draft_routes WHERE draft=$p0",id);
            foreach (var target in pinned.Where(t => HarnessHost.Describe(t.Host).NativeChatWake))
                Execute(tx,"INSERT INTO draft_routes(draft,agent,destination) VALUES($p0,$p1,$p2)",id,target.Agent,Destination(target,folder));
            return new PlanProposal(id,revision,"draft",content);
        });
    }

    internal PlanProposal Approve(string id,int revision) => InTransaction(tx =>
    {
        var draft = ReadDraft(tx,id);
        if (draft.Revision != revision) throw new InvalidOperationException("确认版本已过期，请重新展示当前版本再执行。");
        if (draft.State != "draft") return draft;
        Execute(tx,"UPDATE drafts SET state='approved' WHERE id=$p0",draft.DraftId);
        foreach (var target in draft.Content.Targets)
        {
            if (!HarnessHost.Describe(target.Host).NativeChatWake || target.Slot>0) continue;
            if (draft.Content.Workspace is { } folder)
                Execute(tx,"""
                    INSERT INTO workspace_bindings(workspace,agent,destination) VALUES($p0,$p1,$p2)
                    ON CONFLICT(workspace,agent) DO UPDATE SET destination=excluded.destination
                    """,FolderKey(folder),target.Agent,Destination(target,folder));
            else
                Execute(tx,"""
                    INSERT INTO bindings(project,agent,chat) VALUES($p0,$p1,$p2)
                    ON CONFLICT(project,agent) DO UPDATE SET chat=excluded.chat
                    """,draft.Content.Project,target.Agent,target.ConversationId);
        }
        return draft with { State="approved" };
    });

    private ProjectStore Board(PlanProposal draft,bool readOnly=false) =>
        new(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)),readOnly);

    internal void PublishApproved(PlanProposal draft)
    {
        if (draft.State != "approved") return;
        // Publish is idempotent. The sidecar can finish this boundary after either process exits.
        var spec = draft.Content;
        var hosts=spec.Targets.ToDictionary(t=>t.Agent,t=>t.Host);
        hosts.Add(spec.Coordinator,spec.CoordinatorHost);
        Board(draft).Publish(spec.Coordinator,spec.Plan,spec.Context,spec.Tasks,hosts);
        bool published=InTransaction(tx =>
        {
            if (Execute(tx,"UPDATE drafts SET state='running' WHERE id=$p0 AND state='approved'",draft.DraftId) == 0) return false;
            if (spec.WorkspaceAccess=="workspace-write")
                Execute(tx,"INSERT OR IGNORE INTO run_workspace_access(draft,workspace) VALUES($p0,$p1)",draft.DraftId,spec.Workspace);
            foreach (var target in spec.Targets)
                Execute(tx,"INSERT INTO wakes(ticket,draft,agent,chat,state,touched) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
                    Guid.NewGuid().ToString("N"),draft.DraftId,target.Agent,KnownDestination(tx,Destination(target,spec.Workspace)),
                    HarnessHost.Describe(target.Host).NativeChatWake?"queued":"awaiting_join",Now);
            return true;
        });
        if (published)
        {
            if (spec.Targets.Any(t=>t.Host=="pi")) WakePi(draft with {State="running"});
            if (spec.PiCoordinatorSession is not null) DispatchSignal.Notify(root,DispatchChannel.Pi);
            DispatchSignal.Notify(root,DispatchSignal.ForOrigin(Origin));
            DispatchSignal.Notify(root,DispatchChannel.Progress);
        }
    }

    internal void Reconcile(PiConnection? pi=null)
    {
        if (pi is null) AuditClosed();
        var pending = InTransaction(tx => Select(tx,"""
            SELECT id FROM drafts WHERE state IN ('approved','running') AND
            ($p0 IS NULL OR (workspace=$p0 AND json_extract(spec,'$.PiCoordinatorSession')=$p1)) ORDER BY created
            """,r => r.GetString(0),pi is null?null:FolderKey(pi.Workspace),pi?.Chat),true);
        foreach (var id in pending)
        {
            var draft = ReadDraft(id);
            if (draft.State == "approved") PublishApproved(draft);
            else if (draft.State == "running")
            {
                var board = Board(draft);
                ReopenPending(draft,board);
                var unconfirmed=InTransaction(tx => Select(tx,"SELECT agent FROM wakes WHERE draft=$p0 AND (state='awaiting_join' OR (attempts>0 AND state IN ('sending','sent','uncertain'))) AND NOT EXISTS(SELECT 1 FROM continuations c WHERE c.ticket=wakes.ticket AND c.state IN ('queued','sending'))",
                    r=>r.GetString(0),id),true);
                foreach (string agent in unconfirmed)
                    if (board.HasMember(agent,draft.Content.Targets.Single(t=>t.Agent==agent).Host))
                        InTransaction(tx=>Execute(tx,"UPDATE wakes SET state='started',detail=NULL WHERE draft=$p0 AND agent=$p1 AND state IN ('awaiting_join','sending','sent','uncertain')",id,agent));
                ReconcileContinuations(draft,board);
                if (board.Finished() && board.DispatchWork(draft.Content).Item2.AllSubmittedByOwners) Complete(id,board);
            }
        }
    }

    private void Complete(string id,ProjectStore board)
    {
        bool closed=InTransaction(tx =>
        {
            if (!board.Finished() || Execute(tx,"UPDATE drafts SET state='complete' WHERE id=$p0 AND state='running'",id)==0) return false;
            if (Origin=="antigravity") ScheduleFinalReturn(tx,id);
            Execute(tx,"UPDATE continuations SET state='closed' WHERE ticket IN (SELECT ticket FROM wakes WHERE draft=$p0) AND state IN ('waiting','queued','sending','sent','opened','uncertain')",id);
            Execute(tx,"UPDATE wakes SET state='complete',detail=NULL WHERE draft=$p0 AND state NOT IN ('complete','abandoned')",id);
            return true;
        });
        if (closed)
        {
            DispatchSignal.Notify(root,DispatchSignal.ForOrigin(Origin));
            DispatchSignal.Notify(root,DispatchChannel.Progress);
            if (Origin=="antigravity") DispatchSignal.Notify(root,DispatchChannel.Returns);
        }
    }

    internal PlanProgress Status(string id,bool readOnly=false)
    {
        var draft = ReadDraft(id);
        List<WorkStatus>? tasks=null;
        OriginalHandoff? handoff=null;
        RunActivity? activity=null;
        ProjectStore? board=null;
        if (draft.State is "running" or "complete")
        {
            board=Board(draft,readOnly);
            (tasks,handoff,activity)=board.DispatchWork(draft.Content);
            if (!readOnly)
            {
                if (draft.State=="running" && handoff.AllSubmittedByOwners && tasks.All(t=>t.State=="done")) Complete(draft.DraftId,board);
                else if (tasks.Any(t=>t.State!="done")) ReopenPending(draft,board);
            }
        }
        var progress = InTransaction(tx =>
        {
            var view = ReadDraft(tx,id);
            if (view.State=="complete" && tasks?.Any(t=>t.State!="done")==true) view=view with {State="running"};
            if (view.State=="running" && tasks is {Count:>0} && tasks.All(t=>t.State=="done") && handoff?.AllSubmittedByOwners==true)
                view=view with {State="complete"};
            var interrupted=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='turn_interruptions'") is null?[]:
                Select(tx,"SELECT w.agent FROM wakes w JOIN turn_interruptions i ON i.ticket=w.ticket AND i.detail=w.detail WHERE w.draft=$p0",r=>r.GetString(0),view.DraftId);
            var desktop=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='desktop_links'") is null ? [] : Select(tx,"""
                SELECT w.agent,MAX(l.kind='workspace' AND l.requested),MAX(l.kind='chat' AND l.requested),GROUP_CONCAT(l.issue,' ')
                FROM wakes w JOIN desktop_links l ON l.ticket=w.ticket WHERE w.draft=$p0 GROUP BY w.agent
                """,r=>new KeyValuePair<string,DesktopVisibility>(r.GetString(0),new(r.GetBoolean(1),r.GetBoolean(2),OptionalText(r,3))),view.DraftId);
            var visibility=desktop.ToDictionary();
            var denied=Origin!="codex" || Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='start_denials'") is null
                ? new Dictionary<string,StartPermissionDenial>() : Select(tx,"""
                    SELECT w.agent,s.server,s.at,s.host_step FROM wakes w JOIN start_denials s ON s.ticket=w.ticket
                    WHERE w.draft=$p0 AND s.attempt=w.attempts AND w.state IN ('sent','uncertain')
                    """,r=>new KeyValuePair<string,StartPermissionDenial>(r.GetString(0),
                        new(r.GetString(1),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),r.GetInt32(3))),view.DraftId).ToDictionary();
            var efforts=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='codex_reasoning'") is null ? new Dictionary<string,string>() :
                Select(tx,"SELECT w.agent,r.effort FROM codex_reasoning r JOIN wakes w ON w.ticket=r.ticket WHERE w.draft=$p0",r=>new KeyValuePair<string,string>(r.GetString(0),r.GetString(1)),view.DraftId).ToDictionary();
            var models=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='codex_models'") is null ? new Dictionary<string,string>() :
                Select(tx,"SELECT w.agent,r.model FROM codex_models r JOIN wakes w ON w.ticket=r.ticket WHERE w.draft=$p0",r=>new KeyValuePair<string,string>(r.GetString(0),r.GetString(1)),view.DraftId).ToDictionary();
            var rows=Select(tx,"""
                SELECT w.agent,w.chat,w.state,w.attempts,w.detail,d.destination,
                    (SELECT prev.draft FROM wakes prev JOIN drafts p ON p.id=prev.draft
                     WHERE w.state='queued' AND prev.chat=w.chat AND prev.rowid<w.rowid AND
                     ((p.state='running' AND prev.state NOT IN ('complete','abandoned')) OR
                      (w.chat LIKE 'new:%' AND prev.attempts>0)) ORDER BY prev.rowid LIMIT 1),w.touched
                FROM wakes w LEFT JOIN dedicated_chats d ON d.chat=w.chat WHERE w.draft=$p0 ORDER BY w.rowid
                """,r=>
                {
                    string agent=r.GetString(0),chat=r.GetString(1),state=r.GetString(2);
                    string host=view.Content.Targets.Single(t=>t.Agent==agent).Host;
                    bool native=HarnessHost.Describe(host).NativeChatWake;
                    if (state=="complete" && view.State=="running" && tasks?.Any(t=>t.Task.Assignee==agent && t.State!="done")==true)
                        state="queued";
                    if (!native && state=="awaiting_join" && activity?.Members.Any(m=>m.Name==agent && m.Host==host)==true) state="started";
                    string? destination=IsDedicated(chat)?chat:r.IsDBNull(5)?null:r.GetString(5);
                    return new ChatDelivery(agent,!native || IsDedicated(chat)?null:chat,state,r.GetInt32(3),
                        r.IsDBNull(4)?null:r.GetString(4),destination is null?null:TargetTitle(destination,view.Content.Workspace??"",agent,host,view.Content.Targets.Single(t=>t.Agent==agent).Slot),host,
                        r.IsDBNull(6)?null:r.GetString(6)){TurnInterrupted=interrupted.Contains(agent),Desktop=visibility.GetValueOrDefault(agent),ReportedEffort=efforts.GetValueOrDefault(agent),ReportedModel=models.GetValueOrDefault(agent),
                        SentAt=state=="sent"?DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)):null,
                        StartDenied=activity?.Members.Any(m=>m.Name==agent && m.Host==host)==true?null:denied.GetValueOrDefault(agent)};
                },view.DraftId);
            var beat = (long?)Scalar(tx,"SELECT beat FROM sidecar WHERE id=1");
            return new PlanProgress(view.DraftId,view.Revision,view.RunProject,view.State,beat >= Now - 15000,rows,view.State=="draft"?view.Content:null,tasks,
                ContinuationReceipts(tx,view.DraftId),handoff,activity,view.Content.Division,view.Content.Project,view.Content.Workspace,view.Content.Coordinator)
                { ReasoningEffort=view.Content.ReasoningEffort,Model=view.Content.Model,CoordinatorHost=view.Content.CoordinatorHost,
                    CoordinatorConversationId=view.Content.PiCoordinatorSession is {} piChat?piChat:
                    Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='coordinator_returns'") is null?null:
                    (string?)Scalar(tx,"SELECT chat FROM coordinator_returns WHERE draft=$p0",view.DraftId) };
        },true);
        if (board is null && progress.State is ("running" or "complete")) return Status(id,readOnly);
        // Older sidecars can dispatch a queued continuation but do not write its receipt table.
        // A read-only status query can still prove consumption from the original work claim.
        if (board is not null && progress.Continuations is { Count:>0 } receipts)
            progress=progress with { Continuations=receipts.Select(r=>r.State!="received" &&
                board.SignalConsumed(r.Agent,new(r.TaskId,r.EventSequence)) ? r with { State="received",Detail=null } : r).ToList() };
        if (progress.Deliveries.Any(d=>d.Host=="grok-build"))
        {
            var observations=GrokDesktopIntake.ForRun(root,Origin,id);
            GrokDesktopHook.IncludeOffers(root,Origin,progress,observations);
            var standby=GrokDesktopHook.Active(root,progress.Workspace);
            progress=progress with {Deliveries=progress.Deliveries.Select(d=>d.Host=="grok-build"?
                d with { GrokDesktop=observations.GetValueOrDefault(d.Agent),GrokStandbyChat=standby.GetValueOrDefault(d.Agent) }:d).ToList()};
        }
        if (progress.Deliveries.Any(d=>d.Host=="pi"))
            progress=progress with { Deliveries=progress.Deliveries.Select(d=>d.Host=="pi"?
                PiSessions.Describe(root,Origin,draft,d,progress.Tasks,progress.State=="running"?board?.PiReady(d.Agent):null):d).ToList() };
        if (Peer=="codex" && draft.Content.PiCoordinatorSession is {} piSession && draft.Content.Workspace is {} folder)
            progress=progress with { SidecarOnline=progress.SidecarOnline || PiSessions.Online(root,folder,piSession) };
        return progress with { Display=DescribeProgress(progress) };
    }

    internal bool ContainsPlan(string id) => InTransaction(tx=>Scalar(tx,"SELECT 1 FROM drafts WHERE id=$p0",Id(id)) is not null,true);

    internal List<WorkspaceRun> Runs(string workspace,string? piChat=null)
    {
        string key=FolderKey(Folder(workspace));
        return InTransaction(tx=>Select(tx,"""
            SELECT id,json_extract(spec,'$.Project'),revision,state,created FROM drafts
            WHERE workspace=$p0 AND (json_extract(spec,'$.PiCoordinatorSession') IS $p1)
            ORDER BY created DESC,rowid DESC LIMIT 20
            """,r=>new WorkspaceRun(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4))),key,piChat),true);
    }
}
