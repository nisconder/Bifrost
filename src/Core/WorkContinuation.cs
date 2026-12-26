namespace HarnessBridge;

public sealed record ContinuationReceipt(string Agent,string TaskId,long EventSequence,string State,string? Detail,int Attempts=0);
internal sealed record ReadySignal(string Task,long Sequence);

internal sealed partial class ProjectStore
{
    private static ReadySignal ReadSignal(SqliteDataReader r) => new(r.GetString(0),r.GetInt64(1));
    private const string DeniedTasks = """
        SELECT e.actor,e.task FROM events e JOIN delivery_evidence d ON d.seq=e.seq JOIN tasks t ON t.id=e.task AND t.state!='done'
        WHERE json_extract(d.data,'$.FinishPermissionDenied')=1
          AND e.seq>COALESCE((SELECT MAX(h.seq) FROM events h WHERE h.task=e.task AND h.kind='previous_delivery'),0)
        """;

    // Wake for a new assignment, an answer, or a completed prerequisite. Initial assignments already have a dispatch ticket.
    internal ReadySignal? ReadyToResume(string agent,bool includeHistorical=false,bool codexQueue=false) => ReadRows($"""
        WITH denied(actor,task) AS ({DeniedTasks}), ready(task,signal,priority) AS (
        SELECT t.id,MAX(e.seq) AS signal,1
        FROM tasks t JOIN events e ON
          (e.kind='assigned' AND e.task=t.id AND NOT EXISTS(
              SELECT 1 FROM plan,json_each(plan.original_tasks) spec WHERE json_extract(spec.value,'$.Id')=t.id)) OR
          (e.kind='answer' AND e.recipient=t.assignee AND e.task=t.id) OR
          (e.kind='completed' AND EXISTS(SELECT 1 FROM deps d WHERE d.task=t.id AND d.needs=e.task))
        WHERE t.assignee=$p0 AND t.state='queued'
          AND NOT EXISTS(SELECT 1 FROM denied WHERE denied.actor=$p0 AND denied.task=t.id)
          AND NOT EXISTS(SELECT 1 FROM tasks busy WHERE busy.assignee=$p0 AND busy.state='running')
          AND NOT EXISTS({UnfinishedParent})
        GROUP BY t.id
        UNION ALL
        SELECT COALESCE(e.task,''),e.seq,CASE WHEN e.kind='question' THEN 0 ELSE 2 END FROM events e JOIN members m ON m.name=e.recipient
        WHERE e.recipient=$p0 AND e.seq>m.ack AND ($p1=1 OR e.seq>(SELECT seq FROM wake_baseline WHERE id=1))
          AND NOT EXISTS(SELECT 1 FROM denied WHERE denied.actor=$p0 AND denied.task=e.task)
          AND ((e.kind='message' AND ($p2=0 OR NOT EXISTS(SELECT 1 FROM tasks t WHERE t.state='running' AND t.assignee=$p0)))
             OR e.kind='question' AND
            EXISTS(SELECT 1 FROM questions q WHERE q.id=e.reference AND q.answer IS NULL)))
        SELECT task,signal FROM ready ORDER BY priority,signal DESC,task LIMIT 1
        """,ReadSignal,agent,includeHistorical,codexQueue).SingleOrDefault();

    // Older sidecars do not save every receipt. Infer them from one board snapshot, without changing the catalog.
    internal void InferReceipts(List<ContinuationReceipt> rows,bool includeDenials=false)
    {
        if (rows.All(r=>r.State=="received")) return;
        var pending=rows.Select(r=>r.State=="received" ? null : new { r.Agent,r.TaskId,r.EventSequence });
        // Only the worker pump persists a denial. Acknowledgements take priority over a later denial.
        string blocked=includeDenials?$"WHEN (s.agent,s.task) IN ({DeniedTasks}) THEN 'permission_blocked'":"";
        var results=ReadRows($"""
            WITH signals AS (SELECT key, value->>'Agent' agent, value->>'TaskId' task, value->>'EventSequence' seq FROM json_each($p0))
            SELECT s.key, CASE WHEN m.name IS NOT NULL AND
              CASE WHEN e.kind IN ('message','question') THEN e.recipient=s.agent AND
                (m.ack>=e.seq OR (e.kind='question' AND EXISTS(SELECT 1 FROM questions q WHERE q.id=e.reference AND q.answer IS NOT NULL)))
              ELSE EXISTS(SELECT 1 FROM events c WHERE c.kind='claimed' AND c.actor=s.agent AND c.task=s.task AND c.seq>e.seq) END
              THEN 'received' {blocked} END
            FROM signals s LEFT JOIN events e ON e.seq=s.seq LEFT JOIN members m ON m.name=s.agent
            """,r=>(r.GetInt32(0),Optional(r,1)),JsonSerializer.Serialize(pending));
        foreach (var (i,state) in results)
            if (state is not null) rows[i]=rows[i] with { State=state,Detail=null };
    }
}

internal sealed partial class DispatchCatalog
{
    internal void ObserveWorkerIdle(string chat,bool idle)
    {
        int changed=Write(tx=>idle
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
        var target=draft.State=="running" ? draft.Content.Targets.SingleOrDefault(t=>t.Agent==agent) : null;
        RejectStateIf(target is null, "续接需要已确认运行的计划和该计划的远端成员。");
        if (target.Host=="pi") WakePi(draft,agent,true);
        else
        {
            RejectStateIf(!HarnessHost.Describe(target.Host).NativeChatWake,
                "该宿主通过 MCP project_join 和 work_next 等待任务，尚无原生对话唤醒接口。");
            ReconcileContinuations(draft,Board(draft),agent);
        }
        return Status(id);
    }

    private static List<ContinuationReceipt> ContinuationReceipts(SqliteTransaction tx,string id,bool pending=false,string? agent=null)
    {
        string attempts=pending || HasColumn(tx,"continuations","attempts")?"c.attempts":"0";
        string filter=pending?"AND c.state NOT IN ('received','permission_blocked','closed') AND ($p1 IS NULL OR w.agent=$p1)":"ORDER BY c.signal,c.task";
        return Select(tx,$"""
            SELECT w.agent,c.task,c.signal,c.state,c.detail,{attempts} FROM continuations c JOIN wakes w ON w.ticket=c.ticket
            WHERE w.draft=$p0 {filter}
            """,r=>new ContinuationReceipt(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3),
                Optional(r,4),r.GetInt32(5)),id,agent);
    }

    private void ReconcileContinuations(PlanProposal draft,ProjectStore board,string? expediteAgent=null)
    {
        var workers=ReadRows("""
            SELECT ticket,agent,COALESCE((SELECT observed FROM idle_chats i WHERE i.chat=wakes.chat),0)
            FROM wakes WHERE draft=$p0 AND attempts>0 AND chat NOT LIKE 'new:%'
              AND ($p1 IS NULL OR agent=$p1)
            """,r=>(Ticket:r.GetString(0),Agent:r.GetString(1),IdleSince:r.GetInt64(2)),draft.DraftId,expediteAgent).ToDictionary(w=>w.Agent);
        if (workers.Count==0) return;
        // Resolve all pending signals against the same board snapshot. A live reader can win the race before fallback delivery.
        var waiting=Read(tx=>ContinuationReceipts(tx,draft.DraftId,true,expediteAgent));
        waiting.RemoveAll(r=>!workers.ContainsKey(r.Agent));
        board.InferReceipts(waiting,includeDenials:true);
        var changes=waiting.Where(r=>r.State is "received" or "permission_blocked");
        if (changes.Any()) Write(tx=>ExecuteRows(tx,"""
            UPDATE wakes SET state='started',detail=NULL WHERE ticket=$p0 AND state='queued'
            AND EXISTS(SELECT 1 FROM continuations WHERE ticket=$p0 AND task=$p1 AND signal=$p2 AND state='queued');
            UPDATE continuations SET state=$p3,detail=NULL WHERE ticket=$p0 AND task=$p1 AND signal=$p2
            """,changes.Select(r=>new object[]{workers[r.Agent].Ticket,r.TaskId,r.EventSequence,r.State})));

        bool codexQueue=Origin=="antigravity";
        foreach (var worker in workers.Values)
        {
            if (board.ReadyToResume(worker.Agent,expediteAgent is not null,codexQueue) is not { } signal) continue;
            // A connected work_next receives the commit over A2A. Avoid queueing an extra model turn while it is claiming.
            bool knownIdle=worker.IdleSince>0;
            if ((codexQueue || knownIdle) && expediteAgent is null && board.HasLiveReader(worker.Agent,worker.IdleSince)) continue;
            // One pending notice covers the inbox until the original worker consumes the signal.
            // changes() couples promotion to the same ticket, keeping older sidecars on their existing queue.
            bool queued=Write(tx=>HasRow(tx,"SELECT 1 FROM wakes WHERE ticket=$p0 AND state='started' AND chat NOT LIKE 'new:%'",worker.Ticket)
                && HasRow(tx,"""
                    INSERT OR IGNORE INTO continuations(ticket,task,signal,due,state) VALUES($p0,$p1,$p2,$p3+$p7,'waiting');
                    UPDATE continuations SET state='queued' WHERE ticket=$p0 AND task=$p1 AND signal=$p2
                      AND ((state='waiting' AND (due<=$p3 OR $p4 OR $p6)) OR
                           (NOT $p5 AND state='sent' AND due<=$p3 AND (attempts<2 OR $p4)))
                      AND NOT EXISTS(SELECT 1 FROM continuations other WHERE other.ticket=$p0 AND
                          (other.state IN ('sending','queued') OR ($p5 AND other.state IN ('sent','uncertain'))));
                    UPDATE wakes SET state='queued',touched=$p3,detail=NULL WHERE ticket=$p0 AND changes()=1 RETURNING 1
                    """,worker.Ticket,signal.Task,signal.Sequence,Now,expediteAgent!=null,codexQueue,knownIdle,codexQueue || knownIdle ? 0 : 15_000));
            if (queued && expediteAgent is not null) SignalQueue();
        }
    }
}
