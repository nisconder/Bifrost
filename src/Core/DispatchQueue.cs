namespace HarnessBridge;

internal sealed partial class DispatchCatalog
{
    internal void Beat() => InTransaction(tx => Execute(tx,"""
        INSERT INTO sidecar(id,beat) VALUES(1,$p0) ON CONFLICT(id) DO UPDATE SET beat=excluded.beat
        """,Now));

    internal bool ClaimDesktopStart() => InTransaction(tx =>
    {
        Execute(tx,"INSERT OR IGNORE INTO sidecar(id,beat) VALUES(1,0)");
        return Execute(tx,"UPDATE sidecar SET last_launch=$p0 WHERE id=1 AND beat<$p1 AND last_launch<$p1",Now,Now-15_000)==1;
    });

    internal WakeJob? Claim(IReadOnlyCollection<string>? activeTickets=null,PiConnection? pi=null) => InTransaction(tx =>
    {
        Execute(tx,"""
            UPDATE wakes SET state='uncertain',detail='上次发送进程退出，等待目标聊天确认。'
            WHERE state='sending' AND touched<$p0 AND ($p1 IS NULL OR draft IN
                (SELECT id FROM drafts WHERE workspace=$p1 AND json_extract(spec,'$.PiCoordinatorSession')=$p2))
            """,Now-60_000,pi is null?null:FolderKey(pi.Workspace),pi?.Chat);
        Execute(tx,"""
            UPDATE continuations SET state='uncertain',detail='等待原聊天领取。' WHERE state='sending' AND ticket IN
            (SELECT w.ticket FROM wakes w JOIN drafts d ON d.id=w.draft WHERE w.state='uncertain' AND
                ($p0 IS NULL OR (d.workspace=$p0 AND json_extract(d.spec,'$.PiCoordinatorSession')=$p1)))
            """,pi is null?null:FolderKey(pi.Workspace),pi?.Chat);
        var job = Select(tx,"""
            SELECT w.ticket,w.draft,w.agent,w.chat FROM wakes w JOIN drafts d ON d.id=w.draft
            WHERE w.state='queued' AND w.touched<=$p0 AND d.state='running'
              AND w.chat NOT LIKE 'mcp:%'
              AND ($p2 IS NULL OR (d.workspace=$p2 AND json_extract(d.spec,'$.PiCoordinatorSession')=$p3))
              AND w.ticket NOT IN (SELECT value FROM json_each($p1))
              AND NOT EXISTS(SELECT 1 FROM wakes previous JOIN drafts p ON p.id=previous.draft
                WHERE previous.chat=w.chat AND previous.rowid<w.rowid AND
                  ((p.state='running' AND previous.state NOT IN ('complete','abandoned'))
                   OR (w.chat LIKE 'new:%' AND previous.attempts>0)))
            ORDER BY w.rowid LIMIT 1
            """,r => new WakeJob(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)),Now,
            activeTickets is {Count:>0}?System.Text.Json.JsonSerializer.Serialize(activeTickets):"[]",
            pi is null?null:FolderKey(pi.Workspace),pi?.Chat).SingleOrDefault();
        if (job is not null)
        {
            Execute(tx,"UPDATE wakes SET state='sending',touched=$p1,attempts=attempts+1,detail=NULL WHERE ticket=$p0",job.Ticket,Now);
            if (Scalar(tx,"SELECT signal FROM continuations WHERE ticket=$p0 AND state='queued'",job.Ticket) is long signal)
            {
                Execute(tx,"UPDATE continuations SET state='sending',attempts=attempts+1 WHERE ticket=$p0 AND signal=$p1 AND state='queued'",job.Ticket,signal);
                job=job with { Continuation=true,Signal=signal };
            }
        }
        return job;
    });

    internal void MarkSend(WakeJob job,string state,string? detail)
    {
        if (state is not ("queued" or "sent" or "uncertain" or "settings_blocked")) throw new ArgumentException("无效的投递状态。");
        int changed=InTransaction(tx =>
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
        if (changed>0) DispatchSignal.Notify(root,DispatchChannel.Progress);
    }

    internal (PlanProposal Plan,WakeJob Job) ReadTicket(string ticket) => InTransaction(tx =>
    {
        var job = Select(tx,"SELECT ticket,draft,agent,chat FROM wakes WHERE ticket=$p0 AND attempts>0",
            r => new WakeJob(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)),Id(ticket)).SingleOrDefault()
            ?? throw new ArgumentException($"在任务库 {Path.GetFullPath(root)} 中未找到已投递的启动票据。请核对派工服务和本工程 MCP 适配器的任务库目录。");
        return (ReadDraft(tx,job.DraftId),job);
    },true);

    // The native CLI acknowledges adding input before the desktop consumes it. A work claim can happen
    // independently via A2A, so keep this receipt separate from the state of the individual signal.
    internal bool ReserveOwnerNotice(WakeJob job) => InTransaction(tx=>
        Execute(tx,"INSERT OR IGNORE INTO codex_queue_notices(ticket,signal) VALUES($p0,$p1)",job.Ticket,job.Signal??0)==1);

    internal void Started(WakeJob job)
    {
        int changed=InTransaction(tx =>
        {
            // Only consumption via work_next acknowledges the event that prompted a wake.
            Execute(tx,"DELETE FROM codex_queue_notices WHERE ticket=$p0",job.Ticket);
            Execute(tx,"DELETE FROM idle_chats WHERE chat=$p0",job.Chat);
            int opened=Execute(tx,"UPDATE continuations SET state='opened',detail=NULL WHERE ticket=$p0 AND state IN ('sending','sent','uncertain')",job.Ticket);
            return opened+Execute(tx,"""
                UPDATE wakes SET state='started',detail=NULL,touched=$p1
                WHERE ticket=$p0 AND attempts>0 AND state IN ('queued','sending','sent','uncertain')
                  AND NOT EXISTS(SELECT 1 FROM continuations WHERE ticket=$p0 AND state IN ('queued','sending'))
                """,job.Ticket,Now);
        });
        if (changed>0) DispatchSignal.Notify(root,DispatchChannel.Progress);
    }

    internal void RecordTurnError(WakeJob job,string detail)
    {
        bool changed=InTransaction(tx=>
        {
            if (Execute(tx,"UPDATE wakes SET detail=$p1,state=CASE WHEN state='sent' THEN 'uncertain' ELSE state END WHERE ticket=$p0 AND state IN ('sent','started') AND detail IS NOT $p1",job.Ticket,detail)==0) return false;
            Execute(tx,"INSERT INTO turn_interruptions(ticket,detail,at) VALUES($p0,$p1,$p2) ON CONFLICT(ticket) DO UPDATE SET detail=excluded.detail,at=excluded.at",job.Ticket,detail,Now);
            return true;
        });
        if (changed) DispatchSignal.Notify(root,DispatchChannel.Progress);
    }

    internal void Retry(string id,string agent) => InTransaction(tx =>
    {
        var draft = ReadDraft(tx,id);
        if (Scalar(tx,"SELECT 1 FROM wakes WHERE draft=$p0 AND agent=$p1 AND chat LIKE 'new:%' AND state IN ('sent','uncertain')",draft.DraftId,agent) is not null)
            throw new InvalidOperationException("正在等 Antigravity 确认新对话的编号；重复创建可能产生两个工作对话。");
        if (draft.State!="running" || Execute(tx,"""
            UPDATE wakes SET state='queued',touched=$p2,detail=NULL WHERE draft=$p0 AND agent=$p1
              AND (state IN ('uncertain','settings_blocked') OR (state='sent' AND (touched<$p3 OR EXISTS
                    (SELECT 1 FROM start_denials s WHERE s.ticket=wakes.ticket AND s.attempt=wakes.attempts))) OR (state='started' AND EXISTS
                  (SELECT 1 FROM turn_interruptions i WHERE i.ticket=wakes.ticket AND i.detail=wakes.detail)))
            """,draft.DraftId,agent,Now,Now-60_000) != 1)
            throw new InvalidOperationException("仅可重试有明确阻塞、投递状态不明或超过一分钟仍未确认的启动票据。");
        Execute(tx,"UPDATE continuations SET state='queued' WHERE state='settings_blocked' AND ticket IN (SELECT ticket FROM wakes WHERE draft=$p0 AND agent=$p1)",draft.DraftId,agent);
        Execute(tx,"DELETE FROM codex_queue_notices WHERE ticket IN (SELECT ticket FROM wakes WHERE draft=$p0 AND agent=$p1)",draft.DraftId,agent);
        return true;
    });
}
