namespace HarnessBridge;

public sealed record ChatTarget(string Agent,string? ConversationId=null,bool Dedicated=false,string Host="antigravity",int Slot=0);
public sealed record DraftContent(string Project,string Coordinator,string Plan,string Context,WorkItem[] Tasks,ChatTarget[] Targets,string? Workspace=null,DivisionPreview? Division=null,string CoordinatorHost="codex",bool PublishedBoard=false,string? WorkspaceAccess=null,string? ReasoningEffort=null,string? Model=null)
{
    [JsonIgnore(Condition=WhenWritingNull)]
    public string? PiCoordinatorSession { get; init; }
    internal bool IncludesPi => PiCoordinatorSession is not null || Targets.Any(t=>t.Host=="pi");
    internal ChatTarget Target(string agent) => Targets.Single(t=>t.Agent==agent);
}
public sealed record ExecuteDraftArguments(string DraftId,int Revision);
public sealed record ExecuteDraftCall(string Tool,ExecuteDraftArguments Arguments);
public sealed record PlanProposal(string DraftId,int Revision,string State,DraftContent Content)
{
    public string RunProject => Content.PublishedBoard ? Content.Project : "HB-" + DraftId;
    [JsonIgnore(Condition=WhenWritingNull)]
    public ExecuteDraftCall? AfterConfirmation => State=="draft"
        ? new(PlanDispatch.ExecuteTool,new(DraftId,Revision)) : null;
}
public sealed record DesktopVisibility(bool WorkspaceRequested,bool ChatRequested,string? Issue);
public sealed record StartPermissionDenial(string Server,DateTimeOffset At,int HostStep);
public sealed record ChatDelivery(string Agent,string? ConversationId,string State,int Attempts,string? Detail,string? CreatedTitle=null,
    string Host="antigravity",string? WaitingForDraft=null)
{
    public string Mode => Host=="pi" && Pi is not null ? "pi_extension" : HarnessHost.Describe(Host).NativeChatWake?"native_chat":"mcp_listen";
    [JsonIgnore(Condition=WhenWritingNull)]
    public PiRoute? Pi { get; init; }
    public string? CodexChatUrl => Host=="codex" && Guid.TryParse(ConversationId,out var id)?"codex://threads/"+id.ToString("D"):null;
    public bool TurnInterrupted { get; init; }
    public DateTimeOffset? SentAt { get; init; }
    public DesktopVisibility? Desktop { get; init; }
    public string? ReportedEffort { get; init; }
    public string? ReportedModel { get; init; }
    public StartPermissionDenial? StartDenied { get; init; }
    [JsonIgnore(Condition=WhenWritingNull)]
    public GrokDesktopObservation? GrokDesktop { get; init; }
    [JsonIgnore(Condition=WhenWritingNull)]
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
    // Enumerating the opposite direction must never create or migrate its catalog.
    internal static IEnumerable<DispatchCatalog> Readers(string root, string? only = null)
    {
        foreach (string origin in only is null ? new[] { "codex", "antigravity" } : [only])
            if (File.Exists(Path.Combine(root, FileName(origin)))) yield return new(root, true, origin);
    }

    internal string Origin { get; }
    internal static string PeerFor(string origin) => origin=="codex" ? "antigravity" : "codex";
    internal string Peer => PeerFor(Origin);
    internal DispatchCatalog(string dataRoot,bool readOnly=false,string origin="codex") : base(dataRoot,FileName(origin),readOnly)
    {
        root = dataRoot;
        Origin = origin;
        if (readOnly) return;
        Initialize("""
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
            """, Migrate);
    }

    private static void Migrate(SqliteTransaction migration)
    {
        if (!HasColumn(migration,"drafts","workspace"))
            Execute(migration,"ALTER TABLE drafts ADD COLUMN workspace TEXT");
        if (!HasColumn(migration,"continuations","attempts"))
        {
            Execute(migration,"ALTER TABLE continuations ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0");
            // The previous version did not count attempts. Preserve its already-sent reminders.
            Execute(migration,"UPDATE continuations SET attempts=2 WHERE state IN ('sent','uncertain')");
        }
        Execute(migration,"CREATE INDEX IF NOT EXISTS drafts_workspace ON drafts(workspace,created)");
    }

    internal bool CheckManagedJoin(string id,string agent,string host,PiConnection? pi=null) => Read(tx =>
    {
        if (FindDraft(tx,id) is not { Content.PublishedBoard:false } draft) return false;
        RejectStateIf(draft.State is "draft" or "approved", "工作项尚未发布，成员需等待确认派工完成。");
        string? expected=agent==draft.Content.Coordinator ? draft.Content.CoordinatorHost : draft.Content.Targets.FirstOrDefault(t=>t.Agent==agent)?.Host;
        RejectStateIf(expected is not null && expected!=host, "这个成员已在批准的计划中绑定到其他宿主。");
        RejectStateIf(host=="pi" && !MatchesPi(draft,agent,pi), "请由本工程绑定的 Pi 会话处理该任务。");
        return true;
    });

    internal List<(PlanProposal Draft,string Agent)> Offers(string folder,string host,string? agent) => ReadRows("""
        SELECT d.id,d.revision,d.state,d.spec,w.agent FROM wakes w JOIN drafts d ON d.id=w.draft
        WHERE d.workspace=$p0 AND d.state='running' AND w.chat=('mcp:' || $p1 || ':' || w.agent)
          AND w.state IN ('awaiting_join','started') AND ($p2 IS NULL OR w.agent=$p2)
        ORDER BY d.created,w.rowid
        """,r=>(Proposal(r),r.GetString(4)),FolderKey(folder),host,agent);

    internal void JoinedOffer(string id,string agent) => Write(tx=>Execute(tx,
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
        return HostJson.ChatId(candidate) ?? throw new ArgumentException("请提供目标聊天的完整 UUID 或宿主聊天链接。");
    }

    private const string ExecutedDrafts="SELECT id,revision,state,spec FROM drafts WHERE state IN ('running','complete')";
    private static PlanProposal Proposal(SqliteDataReader r) =>
        new(r.GetString(0),r.GetInt32(1),r.GetString(2),JsonSerializer.Deserialize<DraftContent>(r.GetString(3))!);
    private static PlanProposal? FindDraft(SqliteTransaction tx,string id) =>
        Select(tx,"SELECT id,revision,state,spec FROM drafts WHERE id=$p0",Proposal,Id(id)).SingleOrDefault();
    private static PlanProposal ReadDraft(SqliteTransaction tx,string id) =>
        FindDraft(tx,id) ?? throw new ArgumentException("找不到此草案。");
    internal PlanProposal ReadDraft(string id) => Read(tx => ReadDraft(tx,id));
    internal PlanProposal? FindDraft(string id) => Read(tx => FindDraft(tx,id));

    internal static string? NormalizeEffort(string value)
    {
        string effort=value.Trim().ToLowerInvariant();
        if (effort=="inherit") return null;
        RejectInputIf(effort.Length is 0 or >64 || !effort.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_'),
            "请填写模型提供的思考深度档位，或使用 inherit。");
        return effort;
    }

    internal void ReportSettings(string ticket,InferenceSettings settings) => Write(tx=>
    {
        var (model,effort)=settings;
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
        var workers = ProjectCoordinator.RemoteOwners(validated,coordinator).Order(StringComparer.Ordinal).ToArray();
        RejectInputIf(workers.Length == 0, "计划中至少需要一项交给远端成员的工作。");
        var provided = new Dictionary<string,ChatTarget>();
        foreach (var t in targets ?? [])
        {
            RejectInputIf(t is null || Array.BinarySearch(workers,t.Agent,StringComparer.Ordinal)<0, "每个目标必须对应计划中唯一的远端负责人。");
            var host=HarnessHost.Describe(t.Host);
            RejectInputIf(host.Id==Origin || (pi is not null && host.Id=="pi"), "同一计划请选择一个对端桌面宿主。");
            RejectInputIf(host.NativeChatWake ? t.Dedicated == (t.ConversationId is not null) : t.Dedicated || (host.Id!="pi" && t.ConversationId is not null),
                "原生派工需指定聊天或专用对话。仅 MCP 的成员使用 host 和 agent 加入。");
            RejectInputIf(t.Slot<0 || (t.Slot>0 && !t.Dedicated), "无效的专用对话序号。");
            var target=t.ConversationId is null ? t : t with { ConversationId=host.Id=="pi"?PiSessions.ChatId(t.ConversationId):Conversation(t.ConversationId) };
            RejectInputIf(host.Id=="codex" && target.ConversationId is { } id && codexChats?.Any(c=>c.ConversationId==id)!=true,
                "指定的 Codex 聊天不属于当前工程的活动聊天。");
            RejectInputIf(!provided.TryAdd(t.Agent,target), "同一成员有多个目标。");
        }
        RejectInputIf((draftId is null) != (baseRevision is null), "修订时请同时提供 draftId 和 baseRevision。");
        return Write(tx =>
        {
            var prior = draftId is null ? null : ReadDraft(tx,draftId);
            RejectStateIf(prior is not null && prior.Content.PiCoordinatorSession!=pi?.Chat, "请在最初发起派工的会话中修订计划。");
            if (publishedBoard && Select(tx,$"SELECT id,revision,state,spec FROM drafts WHERE {AdoptedProject}",Proposal,project).SingleOrDefault() is {} saved)
            {
                RejectStateIf(model is not null && InferenceSettings.NormalizeModel(model)!=saved.Content.Model, "已确认的派工使用原模型，重试时请沿用该设置。");
                RejectStateIf(reasoningEffort is not null && NormalizeEffort(reasoningEffort)!=saved.Content.ReasoningEffort,
                    "这个工程已有确认的思考深度，不能通过重复执行变更。");
                RejectStateIf(!CodexAppServer.SameFolder(saved.Content.Workspace,workspace!) || saved.Content.Coordinator!=coordinator ||
                    saved.Content.Plan!=plan || saved.Content.Context!=context ||
                    JsonSerializer.Serialize(saved.Content.Tasks)!=JsonSerializer.Serialize(validated), "原项目已有不同的派工记录，请核对其工作目录和已发布的分工。");
                return saved;
            }
            RejectStateIf(prior is not null && (prior.State != "draft" || prior.Content.Project != project || prior.Content.Coordinator != coordinator),
                "只有同一项目、同一负责人的待确认草案可以修订。");
            string? folder=workspace is null ? prior?.Content.Workspace : Folder(workspace);
            RejectInputIf(pi is not null && !CodexAppServer.SameFolder(folder,pi.Workspace), "Pi 会话只能在当前工程目录发起协作。");
            RejectInputIf(prior?.Content.Workspace is { } previous && !StringComparer.OrdinalIgnoreCase.Equals(previous,folder),
                "这份草案已绑定到另一个工作目录。");
            var pinned = workers.Select(agent => provided.GetValueOrDefault(agent)
                ?? prior?.Content.Targets.FirstOrDefault(t => t.Agent == agent)
                ?? ResolveTarget(tx,project,folder,agent,workers.Length==1,codexChats).Target)
                .Select(t=>t.Host!="pi"?t:Directory.Exists(folder)?PiSessions.Target(root,folder!,t.Agent,t.ConversationId).Target
                    :throw new ArgumentException("Pi 派工需要已存在的工程绝对目录 workspace。")).ToArray();
            RejectInputIf(pinned.Where(t=>t.Host=="pi").GroupBy(t=>t.ConversationId).Any(g=>g.Count()>1), "同一 Pi 会话不能兼任同一计划中的多个角色。");
            RejectInputIf(codexChats is not null && pinned.Any(t=>t.Host=="codex" && t.ConversationId is { } id && !codexChats.Any(c=>c.ConversationId==id)),
                "草案中的 Codex 聊天已归档或移出此工程，请重新预览目标。");
            var routes=pinned.Select(t=>(Target:t,Key:Destination(t,folder))).ToArray();
            RejectInputIf(routes.Select(r=>KnownDestination(tx,r.Key)).Distinct().Count()!=routes.Length,
                "同一轮计划里的不同成员应使用不同对话。");
            string sharedContext=!publishedBoard && folder is not null && !context.Contains(folder,StringComparison.OrdinalIgnoreCase)
                ? ProjectStore.Body($"工程工作目录 {folder}\n\n{context}") : context;
            if (prior?.Content.Division is { } approvedDivision && division is null)
            {
                RejectInputIf(JsonSerializer.Serialize(prior.Content.Tasks)!=JsonSerializer.Serialize(validated),
                    "修订这份结构化计划时请提交完整的负责人、产物和依赖。");
                division=approvedDivision;
            }
            bool targetsCodex=pinned.Any(t=>t.Host=="codex");
            workspaceAccess??=prior?.Content.WorkspaceAccess;
            RejectInputIf(workspaceAccess is not (null or "host-default" or "workspace-write") ||
                (workspaceAccess=="workspace-write" && (Origin!="antigravity" || folder is null || !targetsCodex)),
                "workspaceAccess 可取 host-default，或给明确指定工程目录的 Codex 分工使用 workspace-write。");
            bool piOnly=pinned.All(t=>t.Host=="pi");
            var defaults=prior is not null ? new InferenceSettings(prior.Content.Model,prior.Content.ReasoningEffort)
                : targetsCodex && folder is not null ? WorkspaceSettings(tx,folder)
                : piOnly && folder is not null ? PiSessions.Settings(root,folder) : InferenceSettings.Inherit;
            string? effort=reasoningEffort is null?defaults.Effort:NormalizeEffort(reasoningEffort);
            string? chosenModel=model is null?defaults.Model:InferenceSettings.NormalizeModel(model);
            RejectInputIf(!targetsCodex && !piOnly && (effort is not null || chosenModel is not null),
                "此宿主沿用原聊天设置。模型和推理深度可指定给 Codex 或仅派给 Pi 的计划。");
            RejectInputIf(piOnly && chosenModel is not null && (!chosenModel.Contains('/') || chosenModel.StartsWith('/') || chosenModel.EndsWith('/')),
                "Pi 模型需要提供商/模型编号，例如 provider/model。");
            var content = new DraftContent(project,coordinator,plan,sharedContext,validated,pinned,folder,division,pi is null?Origin:"pi",publishedBoard,workspaceAccess,effort,chosenModel)
                { PiCoordinatorSession=pi?.Chat };
            string serialized = JsonSerializer.Serialize(content);
            if (prior is not null)
            {
                if (JsonSerializer.Serialize(prior.Content) == serialized) return prior;
                RejectStateIf(baseRevision != prior.Revision, "草案已有新版本，请读取或重新审阅最新计划。");
            }
            string id = prior?.DraftId ?? Guid.NewGuid().ToString("N");
            int revision = (prior?.Revision ?? 0) + 1;
            Execute(tx,"""
                INSERT INTO drafts(id,revision,state,spec,created,workspace) VALUES($p0,$p1,'draft',$p2,$p3,$p4)
                ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,spec=excluded.spec,workspace=excluded.workspace
                """,id,revision,serialized,Now,folder is null?null:FolderKey(folder));
            Execute(tx,"DELETE FROM draft_routes WHERE draft=$p0",id);
            ExecuteRows(tx,"INSERT INTO draft_routes(draft,agent,destination) VALUES($p0,$p1,$p2)",
                routes.Where(r=>HarnessHost.Describe(r.Target.Host).NativeChatWake).Select(r=>new object[]{id,r.Target.Agent,r.Key}));
            return new PlanProposal(id,revision,"draft",content);
        });
    }

    internal PlanProposal Approve(string id,int revision) => Write(tx =>
    {
        var draft = ReadDraft(tx,id);
        RejectStateIf(draft.Revision != revision, "确认版本已过期，请重新展示当前版本再执行。");
        if (draft.State != "draft") return draft;
        Execute(tx,"UPDATE drafts SET state='approved' WHERE id=$p0",draft.DraftId);
        var folder=draft.Content.Workspace;
        string key=folder is null ? draft.Content.Project : FolderKey(folder);
        var owners=draft.Content.Targets.Where(t=>HarnessHost.Describe(t.Host).NativeChatWake && t.Slot<=0);
        ExecuteRows(tx,folder is null
            ? "INSERT INTO bindings(project,agent,chat) VALUES($p0,$p1,$p2) " +
              "ON CONFLICT(project,agent) DO UPDATE SET chat=excluded.chat"
            : "INSERT INTO workspace_bindings(workspace,agent,destination) VALUES($p0,$p1,$p2) " +
              "ON CONFLICT(workspace,agent) DO UPDATE SET destination=excluded.destination",
            owners.Select(t=>new object?[]{key,t.Agent,folder is null ? t.ConversationId : Destination(t,folder)}));
        return draft with { State="approved" };
    });

    private ProjectStore Board(PlanProposal draft,bool readOnly=false) =>
        new(ProjectCoordinator.BoardPath(root,draft.RunProject),readOnly);

    internal void PublishApproved(PlanProposal draft)
    {
        if (draft.State != "approved") return;
        // Publish is idempotent. The sidecar can finish this boundary after either process exits.
        var spec = draft.Content;
        var hosts=spec.Targets.ToDictionary(t=>t.Agent,t=>t.Host);
        hosts.Add(spec.Coordinator,spec.CoordinatorHost);
        Board(draft).Publish(spec.Coordinator,spec.Plan,spec.Context,spec.Tasks,hosts);
        bool published=Write(tx =>
        {
            if (Execute(tx,"UPDATE drafts SET state='running' WHERE id=$p0 AND state='approved'",draft.DraftId) == 0) return false;
            if (spec.WorkspaceAccess=="workspace-write")
                Execute(tx,"INSERT OR IGNORE INTO run_workspace_access(draft,workspace) VALUES($p0,$p1)",draft.DraftId,spec.Workspace);
            ExecuteRows(tx,"INSERT INTO wakes(ticket,draft,agent,chat,state,touched) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
                spec.Targets.Select(t=>new object[]{Guid.NewGuid().ToString("N"),draft.DraftId,t.Agent,
                    KnownDestination(tx,Destination(t,spec.Workspace)),HarnessHost.Describe(t.Host).NativeChatWake?"queued":"awaiting_join",Now}));
            return true;
        });
        if (!published) return;
        if (spec.Targets.Any(t=>t.Host=="pi")) WakePi(draft with {State="running"});
        if (spec.PiCoordinatorSession is not null) DispatchSignal.Notify(root,DispatchChannel.Pi);
        SignalQueue();
    }

    private const string Unconfirmed = """
        draft=$p0 AND (state='awaiting_join' OR (attempts>0 AND state IN ('sending','sent','uncertain')))
        AND NOT EXISTS(SELECT 1 FROM continuations c WHERE c.ticket=wakes.ticket AND c.state IN ('queued','sending'))
        """;

    internal void Reconcile(PiConnection? pi=null)
    {
        if (pi is null) AuditClosed();
        var pending = ReadRows($"""
            SELECT id FROM drafts d WHERE state IN ('approved','running') AND {InScope} ORDER BY created
            """,r=>r.GetString(0),pi is null?null:FolderKey(pi.Workspace),pi?.Chat);
        // Read plans lazily. An earlier dispatch can finish while this list is being processed.
        foreach (var draft in pending.Select(ReadDraft))
        {
            if (draft.State=="approved") PublishApproved(draft);
            if (draft.State!="running") continue;
            var board=Board(draft);
            ReopenPending(draft,board);
            if (ReadRows($"SELECT agent FROM wakes WHERE {Unconfirmed}",r=>r.GetString(0),draft.DraftId) is {Count:>0} waiting)
            {
                var members=board.Read(ProjectStore.Members).ToHashSet();
                var targets=draft.Content.Targets.ToLookup(t=>t.Agent);
                var joined=waiting.Where(a=>members.Contains(new(a,targets[a].Single().Host))).ToArray();
                if (joined.Length>0) Write($"UPDATE wakes SET state='started',detail=NULL WHERE {Unconfirmed} AND agent IN (SELECT value FROM json_each($p1))",
                    draft.DraftId,JsonSerializer.Serialize(joined));
            }
            ReconcileContinuations(draft,board);
            if (board.Finished() && board.DispatchWork(draft.Content).Item2.AllSubmittedByOwners) Complete(draft.DraftId,board);
        }
    }

    private static void CloseContinuations(SqliteTransaction tx, string id) => Execute(tx, """
        UPDATE continuations SET state='closed' WHERE ticket IN (SELECT ticket FROM wakes WHERE draft=$p0)
        AND state IN ('waiting','queued','sending','sent','opened','uncertain')
        """, id);

    private void Complete(string id,ProjectStore board)
    {
        bool closed=Write(tx =>
        {
            if (!board.Finished() || Execute(tx,"UPDATE drafts SET state='complete' WHERE id=$p0 AND state='running'",id)==0) return false;
            if (Origin=="antigravity") ScheduleFinalReturn(tx,id);
            CloseContinuations(tx,id);
            Execute(tx,"UPDATE wakes SET state='complete',detail=NULL WHERE draft=$p0 AND state NOT IN ('complete','abandoned')",id);
            return true;
        });
        if (closed)
        {
            SignalQueue();
            if (Origin=="antigravity") DispatchSignal.Notify(root,DispatchChannel.Returns);
        }
    }

    // Read-only views keep the draft, deliveries and page history in one catalog snapshot.
    // A write-capable caller must release its initial read before reconciling the board.
    internal PlanProgress Status(string id,bool readOnly=false) =>
        readOnly ? Read(tx=>Status(id,tx)) : Status(id,null);

    private PlanProgress Status(string id,SqliteTransaction? snapshot)
    {
        var draft=snapshot is null?ReadDraft(id):ReadDraft(snapshot,id);
        var board=draft.State is "running" or "complete"?Board(draft,snapshot is not null):null;
        var (tasks,handoff,activity)=board?.DispatchWork(draft.Content)??default;
        var open=tasks?.Where(t=>t.State!="done").Select(t=>t.Task.Assignee).ToHashSet();
        bool done=open is {Count:0} && handoff?.AllSubmittedByOwners==true;
        if (snapshot is null && board is not null)
        {
            if (draft.State=="running" && done) Complete(draft.DraftId,board);
            else if (open?.Count>0) ReopenPending(draft,board);
        }

        PlanProgress ReadProgress(SqliteTransaction tx)
        {
            var view=snapshot is null?ReadDraft(tx,id):draft;
            if (view.State=="complete" && open?.Count>0) view=view with {State="running"};
            if (view.State=="running" && done) view=view with {State="complete"};
            // Read optional receipts in the same row, even on catalogs from before their introduction.
            var tables=Select(tx,"SELECT name FROM sqlite_master",r=>r.GetString(0)).ToHashSet();
            string Receipt(string table,string value,string condition="") => tables.Contains(table)
                ? $"(SELECT {value} FROM {table} WHERE ticket=w.ticket {condition})" : "NULL";
            string Denial(string column) => Origin=="codex"
                ? Receipt("start_denials",column,"AND attempt=w.attempts AND w.state IN ('sent','uncertain')") : "NULL";
            var members=activity?.Members.ToHashSet();
            var targets=view.Content.Targets.ToLookup(t=>t.Agent);
            var rows=Select(tx,$"""
                SELECT w.agent,w.chat,w.state,w.attempts,w.detail,d.destination,
                    CASE WHEN w.state='queued' THEN ({EarlierWake} ORDER BY prev.rowid LIMIT 1) END,w.touched,
                    {Receipt("turn_interruptions","1","AND detail=w.detail")},
                    {Receipt("codex_reasoning","effort")},{Receipt("codex_models","model")},
                    {Receipt("desktop_links","MAX(kind='workspace' AND requested)")},
                    {Receipt("desktop_links","MAX(kind='chat' AND requested)")},
                    {Receipt("desktop_links","GROUP_CONCAT(issue,' ')")},
                    {Denial("server")},{Denial("at")},{Denial("host_step")}
                FROM wakes w LEFT JOIN dedicated_chats d ON d.chat=w.chat WHERE w.draft=$p0 ORDER BY w.rowid
                """,r=>
                {
                    string agent=r.GetString(0),chat=r.GetString(1),state=r.GetString(2);
                    var target=targets[agent].Single();
                    bool native = HarnessHost.Describe(target.Host).NativeChatWake;
                    bool joined=members?.Contains(new(agent,target.Host))==true;
                    if (state=="complete" && view.State=="running" && open?.Contains(agent)==true) state="queued";
                    if (!native && state=="awaiting_join" && joined) state="started";
                    bool dedicated = IsDedicated(chat);
                    string? title=(dedicated?chat:Optional(r,5)) is {} destination
                        ? TargetTitle(destination,view.Content.Workspace??"",agent,target.Host,target.Slot) : null;
                    return new ChatDelivery(agent,!native || dedicated ? null : chat,state,r.GetInt32(3),
                        Optional(r,4), title, target.Host, Optional(r,6)) {
                        SentAt = state=="sent" ? Timestamp(r,7) : null,
                        TurnInterrupted = !r.IsDBNull(8), ReportedEffort = Optional(r,9), ReportedModel = Optional(r,10),
                        Desktop = r.IsDBNull(11) ? null : new(r.GetBoolean(11),r.GetBoolean(12),Optional(r,13)),
                        StartDenied = joined || r.IsDBNull(14) ? null :
                            new(r.GetString(14),Timestamp(r,15),r.GetInt32(16))
                    };
                },view.DraftId);
            var beat = (long?)Scalar(tx,"SELECT beat FROM sidecar WHERE id=1");
            return new PlanProgress(view.DraftId,view.Revision,view.RunProject,view.State,beat >= Now - 15000,rows,view.State=="draft"?view.Content:null,tasks,
                rows.Count>0 && tables.Contains("continuations")?ContinuationReceipts(tx,view.DraftId):[],
                handoff,activity,view.Content.Division,view.Content.Project,view.Content.Workspace,view.Content.Coordinator)
                { ReasoningEffort=view.Content.ReasoningEffort,Model=view.Content.Model,CoordinatorHost=view.Content.CoordinatorHost,
                    CoordinatorConversationId=view.Content.PiCoordinatorSession ?? (tables.Contains("coordinator_returns")
                        ? (string?)Scalar(tx,"SELECT chat FROM coordinator_returns WHERE draft=$p0",view.DraftId) : null) };
        }
        var progress=snapshot is null?Read(ReadProgress):ReadProgress(snapshot);
        if (board is null && progress.State is ("running" or "complete")) return Status(id);
        if (progress.Continuations is { Count:>0 } receipts) board?.InferReceipts(receipts);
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
        return progress with { Display=snapshot is null?DescribeProgress(progress):DescribeProgress(progress,snapshot) };
    }

    internal void SignalQueue()
    {
        DispatchSignal.Notify(root, DispatchSignal.ForOrigin(Origin));
        DispatchSignal.Notify(root, DispatchChannel.Progress);
    }

    internal List<WorkspaceRun> Runs(string workspace,string? piChat=null)
    {
        string key=FolderKey(Folder(workspace));
        return ReadRows("""
            SELECT id,json_extract(spec,'$.Project'),revision,state,created FROM drafts
            WHERE workspace=$p0 AND (json_extract(spec,'$.PiCoordinatorSession') IS $p1)
            ORDER BY created DESC,rowid DESC LIMIT 20
            """,r=>new WorkspaceRun(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetString(3),Timestamp(r,4)),key,piChat);
    }
}
