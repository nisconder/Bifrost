namespace HarnessBridge;

public sealed record ContinuationReceipt(string Agent,string TaskId,long EventSequence,string State,string? Detail,int Attempts=0);
internal sealed record ReadySignal(string Task,long Sequence);

internal sealed partial class ProjectStore
{
    private static ReadySignal ReadSignal(SqliteDataReader r) => new(r.GetString(0),r.GetInt64(1));
    private const string DeniedTasks = """
        SELECT 1 FROM events e JOIN delivery_evidence d ON d.seq=e.seq JOIN tasks t ON t.id=e.task AND t.state!='done'
        WHERE json_extract(d.data,'$.FinishPermissionDenied')=1
          AND e.seq>COALESCE((SELECT MAX(h.seq) FROM events h WHERE h.task=e.task AND h.kind='previous_delivery'),0)
        """;

    internal ReadySignal? ReadyToResume(string agent,bool includeHistorical=false,bool codexQueue=false) =>
        ReadySignals([agent],includeHistorical,codexQueue).SingleOrDefault().Signal;

    // Prepare the same priority query once for the entire board. Initial assignments have their own dispatch ticket.
    internal List<(string Agent,ReadySignal Signal)> ReadySignals(IEnumerable<string> agents,bool includeHistorical,bool codexQueue) =>
        Read(tx=>SelectRows(tx,$"""
        WITH ready(task,signal,priority) AS (
        SELECT t.id,e.seq,1
        FROM tasks t JOIN events e ON
          (e.kind='assigned' AND e.task=t.id AND NOT EXISTS(
              SELECT 1 FROM plan,json_each(plan.original_tasks) spec WHERE json_extract(spec.value,'$.Id')=t.id)) OR
          (e.kind='answer' AND e.recipient=t.assignee AND e.task=t.id) OR
          (e.kind='completed' AND EXISTS(SELECT 1 FROM deps d WHERE d.task=t.id AND d.needs=e.task))
        WHERE t.assignee=$p0 AND t.state='queued' AND NOT EXISTS({UnfinishedParent})
        UNION ALL
        SELECT COALESCE(e.task,''),e.seq,CASE WHEN e.kind='question' THEN 0 ELSE 2 END FROM events e JOIN members m ON m.name=e.recipient
        WHERE e.recipient=$p0 AND e.seq>m.ack AND ($p1=1 OR e.seq>(SELECT seq FROM wake_baseline WHERE id=1))
          AND (e.kind='message' OR e.kind='question' AND EXISTS(SELECT 1 FROM questions q WHERE q.id=e.reference AND q.answer IS NULL)))
        SELECT task,signal,$p0 FROM ready r WHERE NOT EXISTS({DeniedTasks} AND e.actor=$p0 AND e.task=r.task)
          AND (priority=0 OR (priority=2 AND $p2=0) OR NOT EXISTS(SELECT 1 FROM tasks WHERE assignee=$p0 AND state='running'))
        ORDER BY priority,signal DESC,task LIMIT 1
        """,r=>(r.GetString(2),ReadSignal(r)),agents.Select(a=>new object[]{a,includeHistorical,codexQueue})));

    // Older sidecars do not save every receipt. Infer them from one board snapshot, without changing the catalog.
    internal void InferReceipts(List<ContinuationReceipt> rows,bool includeDenials=false)
    {
        if (rows.All(r=>r.State=="received")) return;
        var pending=rows.Select(r=>r.State=="received" ? null : new { r.Agent,r.TaskId,r.EventSequence });
        // Only the worker pump persists a denial. Acknowledgements take priority over a later denial.
        string blocked=includeDenials?$"WHEN EXISTS({DeniedTasks} AND e.actor=s.agent AND e.task=s.task) THEN 'permission_blocked'":"";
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
            ReconcileWorkers(draft,Board(draft),agent);
        }
        return Status(id);
    }

    private const string Unconfirmed = """
        draft=$p0 AND (state='awaiting_join' OR (attempts>0 AND state IN ('sending','sent','uncertain')))
        AND NOT EXISTS(SELECT 1 FROM continuations c WHERE c.ticket=wakes.ticket AND c.state IN ('queued','sending'))
        """;

    private const string WorkerFilter="w.attempts>0 AND w.chat NOT LIKE 'new:%' AND ($p1 IS NULL OR w.agent=$p1)";

    private static List<ContinuationReceipt> ContinuationReceipts(SqliteTransaction tx,string id,bool pending=false,string? agent=null)
    {
        string attempts=pending || HasColumn(tx,"continuations","attempts")?"c.attempts":"0";
        string filter=pending?$"AND {WorkerFilter} AND c.state NOT IN ('received','permission_blocked','closed')":"ORDER BY c.signal,c.task";
        return Select(tx,$"""
            SELECT w.agent,c.task,c.signal,c.state,c.detail,{attempts} FROM continuations c JOIN wakes w ON w.ticket=c.ticket
            WHERE w.draft=$p0 {filter}
            """,r=>new ContinuationReceipt(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3),
                Optional(r,4),r.GetInt32(5)),id,agent);
    }

    private void ReconcileWorkers(PlanProposal draft,ProjectStore board,string? expediteAgent=null)
    {
        var (workers,waiting,joined)=Read(tx=>
        {
            var active=Select(tx,$"""
                SELECT w.ticket,w.agent,COALESCE(i.observed,0) FROM wakes w LEFT JOIN idle_chats i ON i.chat=w.chat
                WHERE w.draft=$p0 AND {WorkerFilter}
                """,r=>(Ticket:r.GetString(0),Agent:r.GetString(1),IdleSince:r.GetInt64(2)),draft.DraftId,expediteAgent).ToDictionary(w=>w.Agent);
            return (active,active.Count==0 ? [] : ContinuationReceipts(tx,draft.DraftId,true,expediteAgent),
                expediteAgent is null ? Select(tx,$"SELECT agent FROM wakes WHERE {Unconfirmed}",r=>r.GetString(0),draft.DraftId) : []);
        });
        if (joined.Count>0)
        {
            var members=board.Read(ProjectStore.Members).ToHashSet();
            var targets=draft.Content.Targets.ToLookup(t=>t.Agent);
            joined.RemoveAll(a=>!members.Contains(new(a,targets[a].Single().Host)));
        }
        board.InferReceipts(waiting,includeDenials:true);
        var changes=waiting.Where(r=>r.State is "received" or "permission_blocked");
        // Publish both kinds of acknowledgements in order, under the same catalog write lock.
        if (joined.Count>0 || changes.Any()) Write(tx=>
        {
            ExecuteRows(tx,$"UPDATE wakes SET state='started',detail=NULL WHERE {Unconfirmed} AND agent=$p1",
                joined.Select(a=>new object[]{draft.DraftId,a}));
            ExecuteRows(tx,"""
                UPDATE wakes SET state='started',detail=NULL WHERE ticket=$p0 AND state='queued'
                AND EXISTS(SELECT 1 FROM continuations WHERE ticket=$p0 AND task=$p1 AND signal=$p2 AND state='queued');
                UPDATE continuations SET state=$p3,detail=NULL WHERE ticket=$p0 AND task=$p1 AND signal=$p2
                """,changes.Select(r=>new object[]{workers[r.Agent].Ticket,r.TaskId,r.EventSequence,r.State}));
        });
        if (workers.Count==0) return;
        bool codexQueue=Origin=="antigravity";
        foreach (var (agent,signal) in board.ReadySignals(workers.Keys,expediteAgent is not null,codexQueue))
        {
            var worker=workers[agent];
            // A connected work_next receives the commit over A2A. Avoid queueing an extra model turn while it is claiming.
            bool knownIdle=worker.IdleSince>0;
            if ((codexQueue || knownIdle) && expediteAgent is null && board.HasLiveReader(agent,worker.IdleSince)) continue;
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
            if (queued && expediteAgent is not null) DispatchSignal.QueueChanged(root,Origin);
        }
    }
}
