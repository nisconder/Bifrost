using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed record ContinuationReceipt(string Agent,string TaskId,long EventSequence,string State,string? Detail,int Attempts=0);
internal sealed record ReadySignal(string Task,long Sequence);

internal sealed partial class ProjectStore
{
    // Wake for a new assignment, an answer, or a completed prerequisite. Initial assignments already have a dispatch ticket.
    internal ReadySignal? ReadyToResume(string agent,bool includeHistorical=false,bool codexQueue=false) => InTransaction(tx => Select(tx,"""
        WITH denied(task) AS (
          SELECT e.task FROM events e JOIN delivery_evidence d ON d.seq=e.seq JOIN tasks t ON t.id=e.task AND t.state!='done'
          WHERE e.actor=$p0 AND json_extract(d.data,'$.FinishPermissionDenied')=1
            AND e.seq>COALESCE((SELECT MAX(h.seq) FROM events h WHERE h.task=e.task AND h.kind='previous_delivery'),0)
        ), ready(task,signal,priority) AS (
        SELECT t.id,MAX(e.seq) AS signal,1
        FROM tasks t JOIN events e ON
          (e.kind='assigned' AND e.task=t.id AND NOT EXISTS(
              SELECT 1 FROM plan,json_each(plan.original_tasks) spec WHERE json_extract(spec.value,'$.Id')=t.id)) OR
          (e.kind='answer' AND e.recipient=t.assignee AND e.task=t.id) OR
          (e.kind='completed' AND EXISTS(SELECT 1 FROM deps d WHERE d.task=t.id AND d.needs=e.task))
        WHERE t.assignee=$p0 AND t.state='queued'
          AND NOT EXISTS(SELECT 1 FROM denied WHERE denied.task=t.id)
          AND NOT EXISTS(SELECT 1 FROM tasks busy WHERE busy.assignee=$p0 AND busy.state='running')
          AND NOT EXISTS(SELECT 1 FROM deps d JOIN tasks p ON p.id=d.needs WHERE d.task=t.id AND p.state!='done')
        GROUP BY t.id
        UNION ALL
        SELECT COALESCE(e.task,''),e.seq,CASE WHEN e.kind='question' THEN 0 ELSE 2 END FROM events e JOIN members m ON m.name=e.recipient
        WHERE e.recipient=$p0 AND e.seq>m.ack AND ($p1=1 OR e.seq>(SELECT seq FROM wake_baseline WHERE id=1))
          AND NOT EXISTS(SELECT 1 FROM denied WHERE denied.task=e.task)
          AND ((e.kind='message' AND ($p2=0 OR NOT EXISTS(SELECT 1 FROM tasks t WHERE t.state='running' AND t.assignee=$p0)))
             OR e.kind='question' AND
            EXISTS(SELECT 1 FROM questions q WHERE q.id=e.reference AND q.answer IS NULL)))
        SELECT task,signal FROM ready ORDER BY priority,signal DESC,task LIMIT 1
        """,r=>new ReadySignal(r.GetString(0),r.GetInt64(1)),agent,includeHistorical?1:0,codexQueue?1:0).SingleOrDefault(),true);

    internal bool SignalConsumed(string agent,ReadySignal signal) => InTransaction(tx=>Scalar(tx,"""
        SELECT 1 FROM events e JOIN members m ON m.name=$p0 WHERE e.seq=$p2 AND
          CASE WHEN e.kind IN ('message','question') THEN e.recipient=$p0 AND
              (m.ack>=e.seq OR (e.kind='question' AND EXISTS(SELECT 1 FROM questions q WHERE q.id=e.reference AND q.answer IS NOT NULL)))
          ELSE EXISTS(SELECT 1 FROM events c WHERE c.kind='claimed' AND c.actor=$p0 AND c.task=$p1 AND c.seq>e.seq) END
        """,agent,signal.Task,signal.Sequence) is not null,true);

    internal bool FinishPermissionPending(string agent,string task) => InTransaction(tx=>Scalar(tx,"""
        SELECT 1 FROM tasks t JOIN events e ON e.task=t.id JOIN delivery_evidence d ON d.seq=e.seq
        WHERE t.id=$p0 AND t.state!='done' AND e.actor=$p1 AND json_extract(d.data,'$.FinishPermissionDenied')=1
            AND e.seq>COALESCE((SELECT MAX(h.seq) FROM events h WHERE h.task=e.task AND h.kind='previous_delivery'),0) LIMIT 1
        """,task,agent) is not null,true);
}

internal sealed partial class DispatchCatalog
{
    internal void ObserveWorkerIdle(string chat,bool idle)
    {
        int changed=InTransaction(tx=>idle
            ? Execute(tx,"""
                INSERT OR IGNORE INTO idle_chats(chat,observed)
                SELECT $p0,$p1 WHERE EXISTS(SELECT 1 FROM wakes w JOIN drafts d ON w.draft=d.id
                    WHERE w.chat=$p0 AND w.attempts>0 AND d.state IN ('running','complete'))
                """,chat,Now)
            : Execute(tx,"DELETE FROM idle_chats WHERE chat=$p0",chat));
        if (idle && changed>0) DispatchSignal.Notify(root,DispatchSignal.ForOrigin(Origin));
    }

    internal PlanProgress Resume(string id,string agent)
    {
        var draft=ReadDraft(id);
        if (draft.State=="complete")
        {
            ReopenPending(draft,Board(draft,true));
            draft=ReadDraft(id);
            if (draft.State=="complete") return Status(id);
        }
        if (draft.State!="running" || !draft.Content.Targets.Any(t=>t.Agent==agent))
            throw new InvalidOperationException("续接需要已确认运行的计划和该计划的远端成员。");
        if (draft.Content.Targets.Single(t=>t.Agent==agent).Host=="pi")
        {
            WakePi(draft,agent,true);
            return Status(id);
        }
        if (!HarnessHost.Describe(draft.Content.Targets.Single(t=>t.Agent==agent).Host).NativeChatWake)
            throw new InvalidOperationException("该宿主通过 MCP project_join 和 work_next 等待任务，尚无原生对话唤醒接口。");
        ReconcileContinuations(draft,Board(draft),agent);
        return Status(id);
    }

    private static List<ContinuationReceipt> ContinuationReceipts(SqliteTransaction tx,string id)
    {
        if (Scalar(tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='continuations'") is null) return [];
        string attempts=Scalar(tx,"SELECT 1 FROM pragma_table_info('continuations') WHERE name='attempts'") is null?"0":"c.attempts";
        return Select(tx,$"""
            SELECT w.agent,c.task,c.signal,c.state,c.detail,{attempts} FROM continuations c JOIN wakes w ON w.ticket=c.ticket
            WHERE w.draft=$p0 ORDER BY c.signal,c.task
            """,r=>new ContinuationReceipt(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3),
                r.IsDBNull(4)?null:r.GetString(4),r.GetInt32(5)),id);
    }

    private void ReconcileContinuations(PlanProposal draft,ProjectStore board,string? expediteAgent=null)
    {
        var workers=InTransaction(tx=>Select(tx,"""
            SELECT ticket,agent,COALESCE((SELECT observed FROM idle_chats i WHERE i.chat=wakes.chat),0)
            FROM wakes WHERE draft=$p0 AND attempts>0 AND chat NOT LIKE 'new:%'
              AND ($p1 IS NULL OR agent=$p1)
            """,r=>(Ticket:r.GetString(0),Agent:r.GetString(1),IdleSince:r.GetInt64(2)),draft.DraftId,expediteAgent),true);
        foreach (var worker in workers)
        {
            var waiting=InTransaction(tx=>Select(tx,"SELECT task,signal FROM continuations WHERE ticket=$p0 AND state NOT IN ('received','permission_blocked','closed')",
                r=>new ReadySignal(r.GetString(0),r.GetInt64(1)),worker.Ticket),true);
            foreach (var old in waiting)
            {
                var state=board.SignalConsumed(worker.Agent,old)?"received":
                    board.FinishPermissionPending(worker.Agent,old.Task)?"permission_blocked":null;
                if (state is null) continue;
                InTransaction(tx=>
                {
                    // A native A2A wake may have won the race before the fallback was sent.
                    Execute(tx,"""
                        UPDATE wakes SET state='started',detail=NULL WHERE ticket=$p0 AND state='queued'
                        AND EXISTS(SELECT 1 FROM continuations WHERE ticket=$p0 AND task=$p1 AND signal=$p2 AND state='queued')
                        """,worker.Ticket,old.Task,old.Sequence);
                    return Execute(tx,"UPDATE continuations SET state=$p3,detail=NULL WHERE ticket=$p0 AND task=$p1 AND signal=$p2",
                        worker.Ticket,old.Task,old.Sequence,state);
                });
            }

            bool codexQueue=Origin=="antigravity";
            if (board.ReadyToResume(worker.Agent,expediteAgent is not null,codexQueue) is not { } signal) continue;
            // A connected work_next receives the commit over A2A. Avoid queueing an extra model turn while it is claiming.
            bool knownIdle=worker.IdleSince>0;
            if ((codexQueue || knownIdle) && expediteAgent is null && board.HasLiveReader(worker.Agent,worker.IdleSince)) continue;
            bool queued=InTransaction(tx=>
            {
                if (Scalar(tx,"SELECT 1 FROM wakes WHERE ticket=$p0 AND state='started' AND chat NOT LIKE 'new:%'",worker.Ticket) is null)
                    return false;
                Execute(tx,"INSERT OR IGNORE INTO continuations(ticket,task,signal,due,state) VALUES($p0,$p1,$p2,$p3,'waiting')",
                    worker.Ticket,signal.Task,signal.Sequence,Now+(codexQueue || knownIdle ? 0 : 15_000));
                // A native queue acknowledgement is durable. More events use the same inbox, so one pending
                // notification covers them until the original worker checks in or consumes the signal.
                if (Execute(tx,"""
                    UPDATE continuations SET state='queued' WHERE ticket=$p0 AND task=$p1 AND signal=$p2
                      AND ((state='waiting' AND (due<=$p3 OR $p4=1 OR $p6=1)) OR
                           ($p5=0 AND state='sent' AND due<=$p3 AND (attempts<2 OR $p4=1)))
                      AND NOT EXISTS(SELECT 1 FROM continuations other WHERE other.ticket=$p0 AND
                          (other.state IN ('sending','queued') OR ($p5=1 AND other.state IN ('sent','uncertain'))))
                    """,worker.Ticket,signal.Task,signal.Sequence,Now,expediteAgent is null?0:1,codexQueue?1:0,knownIdle?1:0)==0) return false;
                // Reuse the existing ticket and its known UUID. This queue is also understood by a sidecar loaded before this upgrade.
                Execute(tx,"UPDATE wakes SET state='queued',touched=$p1,detail=NULL WHERE ticket=$p0",worker.Ticket,Now);
                return true;
            });
            if (queued && expediteAgent is not null)
            {
                DispatchSignal.Notify(root,DispatchSignal.ForOrigin(Origin));
                DispatchSignal.Notify(root,DispatchChannel.Progress);
            }
        }
    }
}
