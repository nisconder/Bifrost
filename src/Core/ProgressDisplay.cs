using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed record ProgressEvent(DateTimeOffset Time,string Agent,string State,string? Detail);
public sealed record ProgressDisplay(string Stage,string Headline,string Next,string? Problem,string Page,List<ProgressEvent> History,
    string? WorkspaceAccess=null,string? AntigravityWorkspace=null,long EventRevision=0,long CatalogRevision=0);

internal sealed partial class DispatchCatalog
{
    private sealed record PageMeta(bool Final,long BoardRev,long CatalogRev,long Generation,string? Fingerprint,long WrittenAt);
    private long closedPageCursor;
    private long nextClosedPageAudit;

    internal bool DesktopLinkRequested(string ticket,string kind)=>InTransaction(tx=>
        Scalar(tx,"SELECT 1 FROM desktop_links WHERE ticket=$p0 AND kind=$p1 AND requested=1",ticket,kind) is not null,true);
    internal void RecordDesktopLink(string ticket,string kind,string? issue)=>InTransaction(tx=>Execute(tx,"""
        INSERT INTO desktop_links(ticket,kind,requested,issue) VALUES($p0,$p1,$p2,$p3)
        ON CONFLICT(ticket,kind) DO UPDATE SET requested=excluded.requested,issue=excluded.issue
        """,ticket,kind,issue is null?1:0,issue));

    internal void AllowWorkspace(string id,string folder)=>InTransaction(tx=>
    {
        Execute(tx,"INSERT OR IGNORE INTO run_workspace_access(draft,workspace) VALUES($p0,$p1)",id,folder);
        return Execute(tx,"INSERT OR IGNORE INTO workspace_notices(draft) VALUES($p0)",id);
    });
    internal bool MayWrite(string id,string folder)=>InTransaction(tx=>
        Scalar(tx,"SELECT workspace FROM run_workspace_access WHERE draft=$p0",id) is string allowed && CodexAppServer.SameFolder(allowed,folder),true);
    internal void SandboxReceipt(string id,string chat,System.Text.Json.JsonElement response)
    {
        if (!response.TryGetProperty("sandbox",out var sandbox) || sandbox.ValueKind!=System.Text.Json.JsonValueKind.Object ||
            !sandbox.TryGetProperty("type",out var type) || type.GetString() is not { } policy) return;
        InTransaction(tx=>Execute(tx,"INSERT INTO sandbox_receipts(draft,chat,policy,at) VALUES($p0,$p1,$p2,$p3) ON CONFLICT(draft) DO UPDATE SET chat=excluded.chat,policy=excluded.policy,at=excluded.at",id,chat,policy,Now));
    }

    internal (string Draft,string Chat)? ClaimWorkspaceNotice() => InTransaction<(string,string)?>(tx=>
    {
        var rows=Select(tx,"SELECT w.draft,c.chat FROM workspace_notices w JOIN coordinator_returns c ON c.draft=w.draft JOIN drafts d ON d.id=w.draft WHERE w.sent=0 AND d.state='running' LIMIT 1",r=>(r.GetString(0),r.GetString(1)));
        if (rows.Count==0) return null;
        Execute(tx,"UPDATE workspace_notices SET sent=1 WHERE draft=$p0",rows[0].Item1);
        return rows[0];
    });
    internal void RearmWorkspaceNotice(string id)=>InTransaction(tx=>Execute(tx,"UPDATE workspace_notices SET sent=0 WHERE draft=$p0",id));

    private string? AntigravityWorkspace(PlanProgress p)
    {
        if (p.Workspace is not {} folder || Origin!="antigravity" || p.CoordinatorHost=="pi") return null;
        string? chat=InTransaction(tx=>Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='coordinator_returns'") is null?null:
            (string?)Scalar(tx,"SELECT chat FROM coordinator_returns WHERE draft=$p0",p.DraftId),true);
        var paths=chat is not null && File.Exists(Path.Combine(root,FileName("codex")))
            ? new DispatchCatalog(root,true).ReportedFolders(chat) : null;
        if (paths is null) return "AGY 原对话尚无宿主工作区回执。工程路径来自计划。";
        if (paths.Length==0) return "AGY 原对话报告未挂载工程目录，文件操作可能需要单独授权。";
        foreach (string path in paths)
            if (CoversWorkspace(path,folder)) return "AGY 原对话的工作区覆盖本工程："+path;
        foreach (string path in paths)
            if (MalformedDriveUnc(path))
                return $"AGY 原聊天报告无效工作目录 {path}。本次计划的工程 URI 为 {new Uri(folder).AbsoluteUri}。等待宿主重新挂载原聊天。";
        return "AGY 原对话的工作区不包含本工程。宿主报告的目录为 "+string.Join("、",paths);
    }

    internal static bool HasOpenTasks(PlanProgress p) => p.Tasks?.Any(t => t.State != "done") == true;
    internal static bool IsEffectivelyComplete(PlanProgress p) =>
        p.State == "complete" && !HasOpenTasks(p) && (p.OriginalHandoff is null || p.OriginalHandoff.AllSubmittedByOwners);

    private static long SnapshotEventRevision(PlanProgress p)
    {
        long max = 0;
        static void Bump(ref long cur, long? value) { if (value is long v && v > cur) cur = v; }
        foreach (var task in p.Tasks ?? [])
        {
            Bump(ref max, task.Timing?.Ready?.Event);
            Bump(ref max, task.Timing?.Claimed?.Event);
            Bump(ref max, task.Timing?.Completed?.Event);
        }
        foreach (var handoff in p.OriginalHandoff?.Tasks ?? [])
            Bump(ref max, handoff.CompletionEvent);
        foreach (var cont in p.Continuations ?? [])
            Bump(ref max, cont.EventSequence);
        if (p.Activity is { } act)
        {
            foreach (var a in act.LastActions) Bump(ref max,a.Event);
            foreach (var q in act.Questions)
            {
                Bump(ref max, q.QuestionEvent);
                Bump(ref max, q.AnswerEvent);
            }
            foreach (var msg in act.RecentMessages)
                Bump(ref max, msg.Seq);
            foreach (var h in act.Handoffs)
                Bump(ref max, h.Sequence);
        }
        return max;
    }

    private string BoardFilePath(string runProject) =>
        Path.Combine(root, "projects", ProjectCoordinator.ProjectScope(runProject), "project.sqlite");

    private (long MaxSeq, bool HasUnfinished) ReadBoardState(string runProject)
    {
        string dbPath = BoardFilePath(runProject);
        if (!File.Exists(dbPath)) return (0, false);
        try
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 2 };
            using var db = new SqliteConnection(builder.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT COALESCE((SELECT MAX(seq) FROM events),0), EXISTS(SELECT 1 FROM tasks WHERE state!='done')";
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? (reader.GetInt64(0), reader.GetInt64(1) != 0) : (0, false);
        }
        catch (SqliteException) { return (0, false); }
        catch (IOException) { return (0, false); }
    }

    private long AssignedEventRevisionForTasks(PlanProgress p)
    {
        if (p.Tasks is not { Count: > 0 } tasks) return 0;
        string dbPath = BoardFilePath(p.RunProject);
        if (!File.Exists(dbPath)) return 0;
        try
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 2 };
            using var db = new SqliteConnection(builder.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            var placeholders = new string[tasks.Count];
            for (int i = 0; i < tasks.Count; i++)
            {
                string name = "$t" + i;
                placeholders[i] = name;
                cmd.Parameters.AddWithValue(name, tasks[i].Task.Id);
            }
            cmd.CommandText = $"SELECT COALESCE(MAX(seq),0) FROM events WHERE kind='assigned' AND task IN ({string.Join(",", placeholders)})";
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }
        catch (SqliteException) { return 0; }
        catch (IOException) { return 0; }
    }

    internal ProgressDisplay DescribeProgress(PlanProgress p)
    {
        string path=Path.Combine(root,"status",Origin+"-"+p.DraftId+".html");
        var (history, catalogRev)=InTransaction(tx=>
        {
            if (Scalar(tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='progress_events'") is null)
                return (new List<ProgressEvent>(), 0L);
            var list=Select(tx,"SELECT at,agent,state,detail FROM progress_events WHERE draft=$p0 ORDER BY id DESC LIMIT 12",
                r=>new ProgressEvent(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)),r.GetString(1),r.GetString(2),OptionalText(r,3)),p.DraftId);
            long maxId=Convert.ToInt64(Scalar(tx,"SELECT COALESCE(MAX(id),0) FROM progress_events WHERE draft=$p0",p.DraftId) ?? 0L);
            return (list, maxId);
        },true);
        long eventRev = Math.Max(SnapshotEventRevision(p), AssignedEventRevisionForTasks(p));
        string? access=InTransaction(tx=>
        {
            if (Origin!="antigravity" || Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='sandbox_receipts'") is null) return null;
            string? actual=(string?)Scalar(tx,"SELECT policy FROM sandbox_receipts WHERE draft=$p0",p.DraftId);
            bool granted=Scalar(tx,"SELECT 1 FROM run_workspace_access WHERE draft=$p0",p.DraftId) is not null;
            return (actual,granted) switch
            {
                ("workspaceWrite",_)=>"Codex 宿主已确认工程可写",
                ("readOnly",true)=>"工程写入已授权，上一次宿主回执仍为只读",
                ("readOnly",false)=>"Codex 宿主已确认只读",
                (_,true)=>"本次工程写入已授权，等待 Codex 宿主回执",
                _=>null
            };
        },true);
        ProgressDisplay View(string stage,string headline,string next,string? problem=null) =>
            new(stage,headline,next,problem,path,history,access,AntigravityWorkspace(p),eventRev,catalogRev);
        if (IsEffectivelyComplete(p)) return View("complete","原作者已交付全部任务","可在发起聊天查收结果，并在下方核对各项提交事件。");
        if (p.State=="draft") return View("draft","计划待确认","在发起聊天确认这版分工后开始派工。");
        var refused=p.Deliveries.FirstOrDefault(d=>d.StartDenied is not null);
        if (refused?.StartDenied is {} denial)
            return View("blocked",refused.Agent+" 的接单请求已被 Antigravity 拒绝",
                "请在原聊天所属工程核对工具权限。授权生效后，协调方"+(p.SidecarOnline?"可用原票重试。":"需恢复派工服务，再用原票重试。"),
                $"Antigravity 于 {denial.At.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz} 拒绝了 mcp({denial.Server}/work_start)（宿主记录第 {denial.HostStep} 步）。本次请求已结束。");
        var settings=p.Deliveries.FirstOrDefault(d=>d.State=="settings_blocked");
        if (settings?.Host=="antigravity") return View("blocked",settings.Agent+" 的目标工程待核对",
            "创建聊天前已暂停。工程登记匹配后可重试原票据。",settings.Detail);
        if (settings is not null) return View("blocked",settings.Agent+" 的模型或推理深度待匹配","原任务保留，可在设置匹配后重试原票据。",settings.Detail);
        var issue=p.Deliveries.FirstOrDefault(d=>d.State=="uncertain" || (d.State=="started" && d.TurnInterrupted));
        if (issue is not null) return View("blocked",issue.Agent+(issue.State=="started"?" 已领取，工作回合中断":" 的投递待核实"),
            "协调方核对原聊天和最后一次接单回执，排除障碍后续接同一张票据。",issue.Detail??"尚未得到目标聊天的确定回执。");
        var question=p.Activity?.Questions.FirstOrDefault(q=>q.AnswerEvent is null);
        if (question is not null) return View("question",question.Question.TaskId+" 等待 "+question.Question.To+" 答复",
            "问题已留在原任务，收到答复后由负责人续办。",question.Question.Question);
        if (p.Activity?.AwaitingFinishPermission is {Length:>0} pending)
            return View("blocked","交付权限待处理","由原作者的宿主处理授权，原任务保留。",string.Join("、",pending));
        var blockedTask=p.Tasks?.FirstOrDefault(t=>t.State=="blocked");
        if (blockedTask is not null)
            return View("blocked",blockedTask.Task.Id+" 已阻塞，等待 "+blockedTask.Task.Assignee+" 处理",
                "原任务保留，解除阻塞后由负责人续办。",blockedTask.Result);
        if (!p.SidecarOnline && p.Deliveries.Any(d=>HarnessHost.Describe(d.Host).NativeChatWake && d.State!="complete"))
            return View("offline","派工服务离线","保留原票据。服务恢复后继续处理。","派工服务未报告心跳。");
        // A previously closed dispatch may still be queued for reconciliation after its original
        // worker has picked up new work. A task claim is stronger evidence than the wake queue.
        bool IsWorking(string agent)=>p.Tasks?.Any(t=>t.Task.Assignee==agent && t.State=="running")==true;
        var queued=p.Deliveries.FirstOrDefault(d=>d.State=="queued" && !IsWorking(d.Agent));
        if (queued is not null) return View("queued","等待向 "+queued.Agent+" 派工",
            queued.WaitingForDraft is null?"服务会自动投递并等待接单回执。":"同一目标聊天有前序运行，结束后自动投递。",queued.Detail);
        foreach (var d in p.Deliveries.Where(d=>d.Pi is not null))
        {
            var route=d.Pi!;
            var work=p.Tasks?.FirstOrDefault(w=>w.Task.Assignee==d.Agent && w.State=="running")
                ??p.Tasks?.FirstOrDefault(w=>w.Task.Assignee==d.Agent && w.State=="queued" && w.Timing?.Ready is not null);
            if (work is null) continue;
            string label=work.Task.Id+" · Pi ";
            string chat="原会话 "+route.Chat+"。";
            if (d.Detail is not null || route.State is "error" or "launch_timeout")
                return View("blocked",label+"需要续接",chat+"保留原任务，排除问题后用 plan_resume 续接。",d.Detail??"启动后尚未收到 Pi 扩展的就绪回执。");
            if (route.State=="starting") return View("queued",label+"正在启动",chat+"等待工程和工具就绪。");
            if (!route.Online) return View("offline",label+"会话离线",chat+"已保留任务。请核对 Pi 扩展和工程目录。");
            if (work.State=="queued" && d.SentAt is null)
                return View("queued",label+"待领取",chat+(route.State=="busy"?"当前回合结束后自动投递。":"等待 Pi 接收派工。"));
        }
        var sending=p.Deliveries.FirstOrDefault(d=>!IsWorking(d.Agent) &&
            (d.State is "sent" or "sending" || (d.State=="awaiting_join" && d.Pi is null)));
        if (sending?.State=="awaiting_join" && sending.Host=="grok-build")
        {
            if(sending.GrokStandbyChat is not null || sending.GrokDesktop?.Stage is "session" or "offered" or "joined")
                return View("waiting",sending.Agent+" 尚未接单",sending.GrokDesktop is {} seen?
                    $"{seen.Description}（{seen.At.ToLocalTime():MM-dd HH:mm:ss}）。":"已观测到原工程聊天在桌面 stop 钩子中等待，正在等待领取回执。");
            return View("desktop_turn_required","Grok 桌面首轮尚未启动",
                "原任务保留。桌面宿主发起工程聊天回合，或已绑定聊天进入续办等待后，可以领取原票。",
                "尚无可接单的桌面回合回执。此版本的桌面深链只能预填首条消息。");
        }
        if (sending?.State=="awaiting_join") return View("waiting",sending.Agent+" 尚未接单",
            "任务已入队，正在等待该工程的 "+sending.Host+" 聊天接入。最近尚无领取回执。");
        if (sending?.SentAt is {} sent && DateTimeOffset.UtcNow-sent>=TimeSpan.FromMinutes(1))
            return View("overdue","已投递，超过一分钟仍未收到 "+sending.Agent+" 的接单回执",
                "协调方核对原聊天与队列，确认尚未接单后可重试原票据。",sending.Detail);
        if (sending is not null) return View("waiting",sending.State=="sent"?"已投递，等待 "+sending.Agent+" 接单":"正在等待 "+sending.Agent+" 的接单回执",
            "收到目标宿主的真实接单事件后更新。",sending.Detail);
        var current=p.Tasks?.FirstOrDefault(t=>t.State=="running");
        if (current is not null) return View("working",current.Task.Assignee+" 已领取 "+current.Task.Id,"等待原作者提交，交付后通知发起聊天。");
        var ready=p.Tasks?.FirstOrDefault(t=>t.State=="queued" && t.Timing?.Ready is not null);
        if (ready?.Timing?.Claimed is {} claim)
            return View("ready",ready.Task.Id+" 等待原负责人 "+ready.Task.Assignee+" 续办",
                "首次领取事件 #"+claim.Event+"。最近动作与上一次阻塞可在本项详情中查看。");
        if (ready is not null) return View("ready",ready.Task.Id+" 已解锁，等待 "+ready.Task.Assignee+" 领取",
            "就绪事件 #"+ready.Timing!.Ready!.Event+" 已提交。其他负责人可同时领取自己的就绪任务。");
        var waitingTask=p.Tasks?.FirstOrDefault(t=>t.State=="queued");
        if (waitingTask is not null) return View("working","等待 "+waitingTask.Task.Id+" 的前置依赖完成","依赖提交后自动解锁并通知对应负责人。");
        return View("working","已接单，等待下一项任务","任务按原计划的依赖顺序领取。");
    }

    private static string? OptionalText(Microsoft.Data.Sqlite.SqliteDataReader r,int index)=>r.IsDBNull(index)?null:r.GetString(index);

    private static void EnsurePageMetaColumns(SqliteTransaction tx)
    {
        if (Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='board_rev'") is null)
            Execute(tx,"ALTER TABLE progress_pages ADD COLUMN board_rev INTEGER NOT NULL DEFAULT 0");
        if (Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='catalog_rev'") is null)
            Execute(tx,"ALTER TABLE progress_pages ADD COLUMN catalog_rev INTEGER NOT NULL DEFAULT 0");
        if (Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='generation'") is null)
            Execute(tx,"ALTER TABLE progress_pages ADD COLUMN generation INTEGER NOT NULL DEFAULT 0");
        if (Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='fingerprint'") is null)
            Execute(tx,"ALTER TABLE progress_pages ADD COLUMN fingerprint TEXT");
        if (Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='written_at'") is null)
            Execute(tx,"ALTER TABLE progress_pages ADD COLUMN written_at INTEGER NOT NULL DEFAULT 0");
    }

    private static PageMeta? ReadPageMeta(SqliteTransaction tx,string draftId)
    {
        bool extended=Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='board_rev'") is not null;
        if (!extended)
            return Select(tx,"SELECT final FROM progress_pages WHERE draft=$p0",
                r=>new PageMeta(r.GetInt64(0)!=0,0,0,0,null,0),draftId).SingleOrDefault();
        return Select(tx,"SELECT final,board_rev,catalog_rev,generation,fingerprint,written_at FROM progress_pages WHERE draft=$p0",
            r=>new PageMeta(r.GetInt64(0)!=0,r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),OptionalText(r,4),r.GetInt64(5)),draftId).SingleOrDefault();
    }

    internal void SavePage(PlanProgress progress) => TrySavePage(progress);

    internal bool TrySavePage(PlanProgress progress)
    {
        if (progress.Display is null) return false;
        bool effectiveComplete = IsEffectivelyComplete(progress);
        string effectiveState = effectiveComplete ? "complete" : progress.State == "complete" ? "running" : progress.State;
        PlanProgress normalized = effectiveState == progress.State ? progress : progress with { State = effectiveState };
        long boardRev = Math.Max(progress.Display.EventRevision, SnapshotEventRevision(normalized));
        long catalogRev = progress.Display.CatalogRevision;
        string fingerprint = ProgressPage.Fingerprint(normalized, effectiveComplete, boardRev, catalogRev);

        return InTransaction(tx=>
        {
            EnsurePageMetaColumns(tx);
            string? dbState = (string?)Scalar(tx,"SELECT state FROM drafts WHERE id=$p0",normalized.DraftId);
            if (dbState is null) return false;
            var liveBoard = ReadBoardState(normalized.RunProject);
            if (effectiveComplete && (dbState != "complete" || liveBoard.HasUnfinished)) return false;
            if (dbState != normalized.State && !(dbState == "complete" && normalized.State == "running" && (HasOpenTasks(normalized) || liveBoard.HasUnfinished)))
                return false;

            var saved = ReadPageMeta(tx, normalized.DraftId);
            if (saved is not null)
            {
                if (boardRev < saved.BoardRev) return false;
                if (boardRev == saved.BoardRev && catalogRev < saved.CatalogRev) return false;
                if (boardRev == saved.BoardRev && !saved.Final && effectiveComplete && liveBoard.HasUnfinished) return false;

                bool filesPresent = File.Exists(normalized.Display!.Page) && File.Exists(ProgressPage.StateScriptPath(normalized.Display.Page));
                bool sameContent = saved.Fingerprint == fingerprint && saved.Final == effectiveComplete &&
                                   saved.BoardRev == boardRev && saved.CatalogRev == catalogRev && filesPresent;
                if (sameContent && (effectiveComplete || Now - saved.WrittenAt < 25_000))
                    return false;
            }

            long nextGeneration = (saved?.Generation ?? 0) + 1;
            long writtenAt = Now;
            ProgressPage.Write(normalized, nextGeneration, boardRev, catalogRev, fingerprint, effectiveComplete);
            Execute(tx,"""
                INSERT INTO progress_pages(draft,final,board_rev,catalog_rev,generation,fingerprint,written_at)
                VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)
                ON CONFLICT(draft) DO UPDATE SET
                    final=excluded.final,
                    board_rev=excluded.board_rev,
                    catalog_rev=excluded.catalog_rev,
                    generation=excluded.generation,
                    fingerprint=excluded.fingerprint,
                    written_at=excluded.written_at
                """, normalized.DraftId, effectiveComplete ? 1 : 0, boardRev, catalogRev, nextGeneration, fingerprint, writtenAt);
            return true;
        });
    }

    internal List<string> PagesToUpdate()=>InTransaction(tx=>
    {
        var active=Select(tx,"""
            SELECT id FROM drafts WHERE state='running'
            UNION SELECT draft FROM progress_pages WHERE final=0
            """,r=>r.GetString(0));
        var set=new HashSet<string>(active,StringComparer.Ordinal);
        // Normal work_assign reopens via ReopenPending (final=0) and signals Progress immediately.
        // Only sweep a bounded, rate-limited slice of closed pages for legacy no-notification writers.
        if (Now < nextClosedPageAudit) return set.ToList();
        const int batchSize = 8;
        bool extended=Scalar(tx,"SELECT 1 FROM pragma_table_info('progress_pages') WHERE name='board_rev'") is not null;
        string closedQuery=extended
            ? "SELECT d.rowid,p.draft,p.board_rev,d.spec FROM progress_pages p JOIN drafts d ON d.id=p.draft WHERE p.final=1 AND d.rowid>$p0 ORDER BY d.rowid LIMIT $p1"
            : "SELECT d.rowid,p.draft,0,d.spec FROM progress_pages p JOIN drafts d ON d.id=p.draft WHERE p.final=1 AND d.rowid>$p0 ORDER BY d.rowid LIMIT $p1";
        var batch=Select(tx,closedQuery,r=>(Row:r.GetInt64(0),Draft:r.GetString(1),BoardRev:r.GetInt64(2),Spec:r.GetString(3)),closedPageCursor,batchSize);
        foreach (var item in batch)
        {
            if (set.Contains(item.Draft)) continue;
            var content=System.Text.Json.JsonSerializer.Deserialize<DraftContent>(item.Spec);
            if (content is null) continue;
            string runProject=content.PublishedBoard ? content.Project : "HB-"+item.Draft;
            var live=ReadBoardState(runProject);
            if (live.HasUnfinished || (extended && live.MaxSeq > item.BoardRev))
                set.Add(item.Draft);
        }
        closedPageCursor = batch.Count == batchSize ? batch[^1].Row : 0;
        nextClosedPageAudit = Now + (closedPageCursor == 0 ? 30_000 : 1000);
        return set.ToList();
    },true);

    internal (string Chat,string Key)? Alert(PlanProgress p)
    {
        if (Origin!="antigravity" || p.CoordinatorHost=="pi" || p.Display is not { } display) return null;
        bool blocked=display.Stage is "blocked" or "offline" or "overdue" or "desktop_turn_required" || (display.Stage=="queued" && display.Problem is not null);
        return InTransaction<(string,string)?>(tx=>
        {
            if (Scalar(tx,"SELECT chat FROM coordinator_returns WHERE draft=$p0",p.DraftId) is not string chat) return null;
            string? previous=(string?)Scalar(tx,"SELECT signature FROM coordinator_alerts WHERE draft=$p0",p.DraftId);
            string key=blocked?display.Headline+" "+display.Problem:"recovered";
            if (p.State=="complete" || (previous is null && !blocked) || previous==key ||
                (!blocked && display.Stage is "waiting" or "queued")) return null;
            Execute(tx,"INSERT INTO coordinator_alerts(draft,signature) VALUES($p0,$p1) ON CONFLICT(draft) DO UPDATE SET signature=excluded.signature",p.DraftId,key);
            return (chat,key);
        });
    }
    internal void RearmAlert(string id,string key)=>InTransaction(tx=>Execute(tx,"DELETE FROM coordinator_alerts WHERE draft=$p0 AND signature=$p1",id,key));
}
