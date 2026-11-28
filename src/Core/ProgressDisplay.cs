namespace HarnessBridge;

public sealed record ProgressEvent(DateTimeOffset Time,string Agent,string State,string? Detail);
public sealed record ProgressDisplay(string Stage,string Headline,string Next,string? Problem,string Page,List<ProgressEvent> History,
    string? WorkspaceAccess=null,string? AntigravityWorkspace=null);

internal sealed partial class DispatchCatalog
{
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
        if (p.Workspace is not {} folder || Origin!="antigravity") return null;
        string? chat=InTransaction(tx=>Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='coordinator_returns'") is null?null:
            (string?)Scalar(tx,"SELECT chat FROM coordinator_returns WHERE draft=$p0",p.DraftId),true);
        var paths=chat is not null && File.Exists(Path.Combine(root,FileName("codex")))
            ? new DispatchCatalog(root,true).ReportedFolders(chat) : null;
        if (paths is null) return "AGY 原对话尚无宿主工作区回执。工程路径来自计划。";
        if (paths.Length==0) return "AGY 原对话报告未挂载工程目录，文件操作可能需要单独授权。";
        foreach (string path in paths)
        {
            string relative=Path.GetRelativePath(path,folder);
            if (!Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                return "AGY 原对话的工作区覆盖本工程："+path;
        }
        return "AGY 原对话的工作区不包含本工程。宿主报告的目录为 "+string.Join("、",paths);
    }

    internal ProgressDisplay DescribeProgress(PlanProgress p)
    {
        string path=Path.Combine(root,"status",Origin+"-"+p.DraftId+".html");
        var history=InTransaction(tx=>Scalar(tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='progress_events'") is null
            ? new List<ProgressEvent>() : Select(tx,"SELECT at,agent,state,detail FROM progress_events WHERE draft=$p0 ORDER BY id DESC LIMIT 12",
                r=>new ProgressEvent(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)),r.GetString(1),r.GetString(2),OptionalText(r,3)),p.DraftId),true);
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
            new(stage,headline,next,problem,path,history,access,AntigravityWorkspace(p));
        if (p.State=="complete") return View("complete","原作者已交付全部任务","可在发起聊天查收结果，并在下方核对各项提交事件。");
        if (p.State=="draft") return View("draft","计划待确认","在发起聊天确认这版分工后开始派工。");
        if (!p.SidecarOnline) return View("offline","派工服务离线","保留原票据。服务恢复后继续处理。","派工服务未报告心跳。");
        var settings=p.Deliveries.FirstOrDefault(d=>d.State=="settings_blocked");
        if (settings is not null) return View("blocked",settings.Agent+" 的思考深度待匹配","原任务保留，可在设置匹配后重试原票据。",settings.Detail);
        var issue=p.Deliveries.FirstOrDefault(d=>d.State=="uncertain" || (d.State=="started" && d.TurnInterrupted));
        if (issue is not null) return View("blocked",issue.Agent+(issue.State=="started"?" 已领取，工作回合中断":" 的投递待核实"),
            "协调方核对原聊天和最后一次接单回执，排除障碍后续接同一张票据。",issue.Detail??"尚未得到目标聊天的确定回执。");
        var question=p.Activity?.Questions.FirstOrDefault(q=>q.AnswerEvent is null);
        if (question is not null) return View("question",question.Question.TaskId+" 等待 "+question.Question.To+" 答复",
            "问题已留在原任务，收到答复后由负责人续办。",question.Question.Question);
        if (p.Activity?.AwaitingFinishPermission is {Length:>0} pending)
            return View("blocked","交付权限待处理","由原作者的宿主处理授权，原任务保留。",string.Join("、",pending));
        var queued=p.Deliveries.FirstOrDefault(d=>d.State=="queued");
        if (queued is not null) return View("queued","等待向 "+queued.Agent+" 派工",
            queued.WaitingForDraft is null?"服务会自动投递并等待接单回执。":"同一目标聊天有前序运行，结束后自动投递。",queued.Detail);
        var sending=p.Deliveries.FirstOrDefault(d=>d.State is "sent" or "sending" or "awaiting_join");
        if (sending?.SentAt is {} sent && DateTimeOffset.UtcNow-sent>=TimeSpan.FromMinutes(1))
            return View("overdue","已投递，超过一分钟仍未收到 "+sending.Agent+" 的接单回执",
                "协调方核对原聊天与队列，确认尚未接单后可重试原票据。",sending.Detail);
        if (sending is not null) return View("waiting",sending.State=="sent"?"已投递，等待 "+sending.Agent+" 接单":"正在等待 "+sending.Agent+" 的接单回执",
            "收到目标宿主的真实接单事件后更新。",sending.Detail);
        var current=p.Tasks?.FirstOrDefault(t=>t.State=="running");
        if (current is not null) return View("working",current.Task.Assignee+" 已领取 "+current.Task.Id,"等待原作者提交，交付后通知发起聊天。");
        var ready=p.Tasks?.FirstOrDefault(t=>t.State=="queued" && t.Timing?.Ready is not null);
        if (ready is not null) return View("ready",ready.Task.Id+" 已解锁，等待 "+ready.Task.Assignee+" 领取",
            "就绪事件 #"+ready.Timing!.Ready!.Event+" 已提交。其他负责人可同时领取自己的就绪任务。");
        return View("working","已接单，等待下一项任务","任务按原计划的依赖顺序领取。");
    }

    private static string? OptionalText(Microsoft.Data.Sqlite.SqliteDataReader r,int index)=>r.IsDBNull(index)?null:r.GetString(index);

    internal void SavePage(PlanProgress progress)
    {
        if (progress.Display is null) return;
        InTransaction(tx=>
        {
            if ((string?)Scalar(tx,"SELECT state FROM drafts WHERE id=$p0",progress.DraftId)!=progress.State) return 0;
            ProgressPage.Write(progress);
            return Execute(tx,"INSERT INTO progress_pages(draft,final) VALUES($p0,$p1) ON CONFLICT(draft) DO UPDATE SET final=excluded.final",
                progress.DraftId,progress.State=="complete"?1:0);
        });
    }

    internal List<string> PagesToUpdate()=>InTransaction(tx=>Select(tx,"""
        SELECT id FROM drafts WHERE state='running'
        UNION SELECT draft FROM progress_pages WHERE final=0
        """,r=>r.GetString(0)),true);

    internal (string Chat,string Key)? Alert(PlanProgress p)
    {
        if (Origin!="antigravity" || p.Display is not { } display) return null;
        bool blocked=display.Stage is "blocked" or "offline" or "overdue" || (display.Stage=="queued" && display.Problem is not null);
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
