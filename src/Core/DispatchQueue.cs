namespace HarnessBridge;

internal sealed partial class DispatchCatalog
{
    internal void Beat() => Write(tx => Execute(tx,"""
        INSERT INTO sidecar(id,beat) VALUES(1,$p0) ON CONFLICT(id) DO UPDATE SET beat=excluded.beat
        """,Now));

    internal bool ClaimDesktopStart() => Write(tx =>
    {
        Execute(tx,"INSERT OR IGNORE INTO sidecar(id,beat) VALUES(1,0)");
        return Execute(tx,"UPDATE sidecar SET last_launch=$p0 WHERE id=1 AND beat<$p1 AND last_launch<$p1",Now,Now-15_000)==1;
    });

    // The status view and the claim must agree about which earlier run owns a chat.
    private const string EarlierWake = """
        SELECT prev.draft FROM wakes prev JOIN drafts p ON p.id=prev.draft
        WHERE prev.chat=w.chat AND prev.rowid<w.rowid AND
          ((p.state='running' AND prev.state NOT IN ('complete','abandoned')) OR (w.chat LIKE 'new:%' AND prev.attempts>0))
        """;
    private static WakeJob ReadJob(SqliteDataReader r) => new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3));

    internal WakeJob? Claim(IReadOnlyCollection<string>? activeTickets=null,PiConnection? pi=null) => Write(tx =>
    {
        string? folder=pi is null?null:FolderKey(pi.Workspace);
        Execute(tx,"""
            UPDATE wakes SET state='uncertain',detail='上次发送进程退出，等待目标聊天确认。'
            WHERE state='sending' AND touched<$p0 AND ($p1 IS NULL OR draft IN
                (SELECT id FROM drafts WHERE workspace=$p1 AND json_extract(spec,'$.PiCoordinatorSession')=$p2))
            """,Now-60_000,folder,pi?.Chat);
        Execute(tx,"""
            UPDATE continuations SET state='uncertain',detail='等待原聊天领取。' WHERE state='sending' AND ticket IN
            (SELECT w.ticket FROM wakes w JOIN drafts d ON d.id=w.draft WHERE w.state='uncertain' AND
                ($p0 IS NULL OR (d.workspace=$p0 AND json_extract(d.spec,'$.PiCoordinatorSession')=$p1)))
            """,folder,pi?.Chat);
        var job = Select(tx,$"""
            UPDATE wakes SET state='sending',touched=$p0,attempts=attempts+1,detail=NULL WHERE ticket=(
              SELECT w.ticket FROM wakes w JOIN drafts d ON d.id=w.draft
              WHERE w.state='queued' AND w.touched<=$p0 AND d.state='running' AND w.chat NOT LIKE 'mcp:%'
                AND ($p2 IS NULL OR (d.workspace=$p2 AND json_extract(d.spec,'$.PiCoordinatorSession')=$p3))
                AND w.ticket NOT IN (SELECT value FROM json_each($p1)) AND NOT EXISTS({EarlierWake})
              ORDER BY w.rowid LIMIT 1)
            RETURNING ticket,draft,agent,chat
            """,ReadJob,Now,activeTickets is {Count:>0}?JsonSerializer.Serialize(activeTickets):"[]",folder,pi?.Chat).SingleOrDefault();
        if (job is null) return null;
        return Scalar(tx,"""
            UPDATE continuations SET state='sending',attempts=attempts+1 WHERE ticket=$p0 AND state='queued' RETURNING signal
            """,job.Ticket) is long signal ? job with { Continuation=true,Signal=signal } : job;
    });

    private void UpdateProgress(Func<SqliteTransaction,int> change)
    {
        if (Write(change)>0) DispatchSignal.Notify(root,DispatchChannel.Progress);
    }

    internal void MarkSend(WakeJob job,string state,string? detail)
    {
        RejectInputIf(state is not ("queued" or "sent" or "uncertain" or "settings_blocked"), "无效的投递状态。");
        UpdateProgress(tx =>
        {
            if (job.Continuation && Execute(tx,"""
                UPDATE continuations SET state=$p1,detail=$p2,due=$p3 WHERE ticket=$p0 AND signal=$p4 AND state='sending'
                """,job.Ticket,state,detail,Now+60_000,job.Signal)==0)
            {
                // A claim or a host permission report can arrive before the native send returns.
                return Execute(tx,"""
                    UPDATE wakes SET state='started',detail=NULL WHERE ticket=$p0 AND state='sending' AND NOT EXISTS(
                        SELECT 1 FROM continuations WHERE ticket=$p0 AND state IN ('sending','queued'))
                    """,job.Ticket);
            }
            var delivery=job.Continuation && state is ("sent" or "uncertain") ? "started" : state;
            return Execute(tx,"""
                UPDATE wakes SET state=$p1,detail=$p2,touched=$p3 WHERE ticket=$p0 AND state='sending'
                """,job.Ticket,delivery,detail,Now+(state=="queued"?5000:0));
        });
    }

    private static WakeJob? IssuedTicket(SqliteTransaction tx,string ticket) =>
        Select(tx,"SELECT ticket,draft,agent,chat FROM wakes WHERE ticket=$p0 AND attempts>0",ReadJob,ticket).SingleOrDefault();

    internal (PlanProposal Plan,WakeJob Job) ReadTicket(string ticket) => Read(tx =>
    {
        var job = IssuedTicket(tx,Id(ticket))
            ?? throw new ArgumentException($"在任务库 {Path.GetFullPath(root)} 中未找到已投递的启动票据。请核对派工服务和本工程 MCP 适配器的任务库目录。");
        return (ReadDraft(tx,job.DraftId),job);
    });

    // The native CLI acknowledges adding input before the desktop consumes it. A work claim can happen
    // independently via A2A, so keep this receipt separate from the state of the individual signal.
    internal bool ReserveOwnerNotice(WakeJob job) => Write(tx=>
        Execute(tx,"INSERT OR IGNORE INTO codex_queue_notices(ticket,signal) VALUES($p0,$p1)",job.Ticket,job.Signal??0)==1);

    internal void Started(WakeJob job) => UpdateProgress(tx =>
    {
        // Only consumption via work_next acknowledges the event that prompted a wake.
        Execute(tx,"DELETE FROM codex_queue_notices WHERE ticket=$p0; DELETE FROM idle_chats WHERE chat=$p1",job.Ticket,job.Chat);
        int opened=Execute(tx,"UPDATE continuations SET state='opened',detail=NULL WHERE ticket=$p0 AND state IN ('sending','sent','uncertain')",job.Ticket);
        return opened+Execute(tx,"""
            UPDATE wakes SET state='started',detail=NULL,touched=$p1
            WHERE ticket=$p0 AND attempts>0 AND state IN ('queued','sending','sent','uncertain')
              AND NOT EXISTS(SELECT 1 FROM continuations WHERE ticket=$p0 AND state IN ('queued','sending'))
            """,job.Ticket,Now);
    });

    internal void RecordTurnError(WakeJob job,string detail) => UpdateProgress(tx =>
    {
        if (Execute(tx,"UPDATE wakes SET detail=$p1,state=CASE WHEN state='sent' THEN 'uncertain' ELSE state END WHERE ticket=$p0 AND state IN ('sent','started') AND detail IS NOT $p1",job.Ticket,detail)==0) return 0;
        Execute(tx,"INSERT INTO turn_interruptions(ticket,detail,at) VALUES($p0,$p1,$p2) ON CONFLICT(ticket) DO UPDATE SET detail=excluded.detail,at=excluded.at",job.Ticket,detail,Now);
        return 1;
    });

    internal void Retry(string id,string agent) => Write(tx =>
    {
        var draft = ReadDraft(tx,id);
        RejectStateIf(HasRow(tx,"SELECT 1 FROM wakes WHERE draft=$p0 AND agent=$p1 AND chat LIKE 'new:%' AND state IN ('sent','uncertain')",draft.DraftId,agent),
            "正在等 Antigravity 确认新对话的编号；重复创建可能产生两个工作对话。");
        if (draft.State!="running" || Execute(tx,"""
            UPDATE wakes SET state='queued',touched=$p2,detail=NULL WHERE draft=$p0 AND agent=$p1
              AND (state IN ('uncertain','settings_blocked') OR (state='sent' AND (touched<$p3 OR EXISTS
                    (SELECT 1 FROM start_denials s WHERE s.ticket=wakes.ticket AND s.attempt=wakes.attempts))) OR (state='started' AND EXISTS
                  (SELECT 1 FROM turn_interruptions i WHERE i.ticket=wakes.ticket AND i.detail=wakes.detail)))
            """,draft.DraftId,agent,Now,Now-60_000) != 1)
            throw new InvalidOperationException("仅可重试有明确阻塞、投递状态不明或超过一分钟仍未确认的启动票据。");
        return Execute(tx,"""
            UPDATE continuations SET state='queued' WHERE state='settings_blocked' AND ticket IN (SELECT ticket FROM wakes WHERE draft=$p0 AND agent=$p1);
            DELETE FROM codex_queue_notices WHERE ticket IN (SELECT ticket FROM wakes WHERE draft=$p0 AND agent=$p1)
            """,draft.DraftId,agent);
    });
}
