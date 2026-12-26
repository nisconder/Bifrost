namespace HarnessBridge;

internal sealed partial class ProjectStore
{
    private static bool SourcePayload(string text) =>
        Regex.IsMatch(text,@"(?im)^\s*(?:```(?:tsx?|jsx?|css|html|csharp|python|diff|glsl|json|bash)\b|diff --git |@@ -\d|(?:export\s+(?:default\s+)?(?:function|class|const|interface|type)|import\s+(?:[\w*{]+).*?\s+from|using\s+System[.;]|#include\s*[<""]))") ||
        (text.Length>2048 && Regex.IsMatch(text,@"(?im)(?:base64[,;:]|源码.{0,12}分块|file chunk|part \d+/\d+|\n[ \t]*(?:const|function|return|export|import|class)\s)"));
    private static void CheckFileHandoff(SqliteTransaction tx,string text) =>
        RejectStateIf((text.Length>4096 || SourcePayload(text)) && HasRow(tx,"SELECT 1 FROM planned_hosts LIMIT 1"),
            "本工程的消息上限为 4096 个字符。源码或长正文请在获准目录保存文件，用 evidence.files 发送路径、SHA-256 和简短测试结果。写入受限时保留原任务阻塞。");
    private const string EventFields = "seq,kind,actor,recipient,task,reference,body";
    private const string EventEvidence = "(SELECT data FROM delivery_evidence d WHERE d.seq=events.seq)";
    private static TaskEvidence? ReadEvidence(SqliteDataReader r,int i) =>
        Optional(r,i) is {} data ? JsonSerializer.Deserialize<TaskEvidence>(data) : null;
    private static ProjectEvent ReadEvent(SqliteDataReader r) =>
        new(r.GetInt64(0),r.GetString(1),r.GetString(2),Optional(r,3),Optional(r,4),Optional(r,5),r.GetString(6),
            r.FieldCount>7?ReadEvidence(r,7):null);
    private static WorkQuestion ReadQuestion(SqliteDataReader r) =>
        new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),Optional(r,5));
    private const string QuestionFields = "id,task,asker,recipient,question,answer";

    private static WorkQuestion? Question(SqliteTransaction tx, string id) =>
        Select(tx,$"SELECT {QuestionFields} FROM questions WHERE id=$p0",ReadQuestion,id).SingleOrDefault();

    private static TaskReview? LatestReview(SqliteTransaction tx,string id) => Select(tx,"""
        SELECT r.completion,r.request,e.body FROM task_reviews r JOIN events e ON e.seq=r.request
        WHERE r.task=$p0 ORDER BY r.request DESC LIMIT 1
        """,r=>new TaskReview(r.GetInt64(0),r.GetInt64(1),r.GetString(2)),id).SingleOrDefault();

    private const string UnfinishedParent="SELECT 1 FROM deps d JOIN tasks p ON p.id=d.needs WHERE d.task=t.id AND p.state!='done'";
    private const string NextTask = $"""
        SELECT COALESCE(
          (SELECT id FROM tasks WHERE assignee=$p0 AND state='running' ORDER BY rowid LIMIT 1),
          (SELECT id FROM tasks t WHERE assignee=$p0 AND state='queued' AND NOT EXISTS({UnfinishedParent}) ORDER BY rowid LIMIT 1)
        ) AS id
        """;

    private sealed record TaskRow(WorkItem Task,string CreatedBy,string State,string? Result,TaskEvidence? Evidence,bool Blocked);
    private sealed record Milestone(string Task,string Kind,WorkMoment At);

    // Mutations and claims read just the selected rows. Only board views and handoffs need the history.
    private static List<TaskRow> TaskRows(SqliteTransaction tx,string filter,string? key=null,bool initial=false)
    {
        string evidence = key is not null || HasSchema(tx,"delivery_evidence") ? """
            (SELECT data FROM delivery_evidence d JOIN events e USING(seq) WHERE t.state='done' AND e.task=t.id AND e.kind='completed')
            """ : "NULL";
        return Select(tx,$"""
            SELECT id,assignee,instruction,acceptance,creator,state,result,{evidence},
              (SELECT json_group_array(needs ORDER BY needs) FROM deps WHERE task=t.id {(initial?"AND initial=1":"")}),
              EXISTS({UnfinishedParent}) FROM tasks t {filter}
            """,r=>new TaskRow(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),JsonSerializer.Deserialize<string[]>(r.GetString(8))),
                r.GetString(4),r.GetString(5),Optional(r,6),ReadEvidence(r,7),r.GetBoolean(9)),key is null?[]:[key]);
    }

    // Updates need ownership and state, not the instruction, evidence or event history.
    private static (string Owner,string State,string? Result,string Dependencies) CurrentTask(SqliteTransaction tx,string task,string actor,bool review=false)
    {
        var row=Select(tx,"""
            SELECT assignee,state,result,(SELECT json_group_array(needs) FROM deps WHERE task=t.id) FROM tasks t WHERE id=$p0
            """,r=>(Owner:r.GetString(0),r.GetString(1),Optional(r,2),r.GetString(3)),task).SingleOrDefault();
        RejectInputIf(row.Owner is null, review ? "未找到原任务。" : "未找到任务。");
        RejectStateIf(!review && row.Owner!=actor, "只有这项任务的负责人能变更其状态。");
        return row;
    }

    private static List<WorkStatus> WorkResults(SqliteTransaction tx,TaskRow? current=null,Dictionary<string,long>? open=null)
    {
        var tasks=current is null ? TaskRows(tx,"ORDER BY rowid") : [current with { State="running" }];
        if (current?.Task.DependsOn is { Length:>0 })
            tasks.AddRange(TaskRows(tx,"WHERE id IN (SELECT needs FROM deps WHERE task=$p0) ORDER BY id",current.Task.Id));
        var history=Milestones(tx,current?.Task.Id,tasks);
        return tasks.ConvertAll(t=>
        {
            var events=history[t.Task.Id];
            long since=events.LastOrDefault(e=>e.Kind=="review")?.At.Event??0;
            if (t.State!="done") open?.Add(t.Task.Id,since);
            var claim=events.FirstOrDefault(e=>e.Kind=="claimed" && e.At.Event>since)?.At;
            // An already claimed task keeps its ready time if a parent is later sent back.
            var ready=claim is null && t.Blocked ? null : events.Where(e=>e.Kind is "assigned" or "review")
                .Concat(t.Task.DependsOn!.SelectMany(parent=>history[parent]).Where(e=>e.Kind is "completed" or "previous_delivery"))
                .Where(e=>claim is null || e.At.Event<claim.Event).MaxBy(e=>e.At.Event)?.At;
            var complete=events.LastOrDefault(e=>e.Kind=="completed")?.At;
            return new WorkStatus(t.Task,t.CreatedBy,t.State,t.Result,t.Evidence,new(ready,claim,complete));
        });
    }

    private static ILookup<string,Milestone> Milestones(SqliteTransaction tx,string? id,List<TaskRow> tasks)
    {
        // The parents' own prerequisites can set their ready time, even though they are not part of this packet.
        var deps=id is null || tasks.Count==1 ? [] : tasks.SelectMany(t=>t.Task.DependsOn!).Distinct().ToArray();
        bool reviews=id is not null || HasSchema(tx,"task_reviews");
        bool clock=id is not null || HasRow(tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='event_clock'");
        string filter=id is null?"e.task IS NOT NULL":deps.Length==0?"e.task=$p0":"e.task IN (SELECT value FROM json_each($p0))";
        return Select(tx,$"""
            SELECT e.task,{(reviews?"CASE WHEN r.request IS NOT NULL THEN 'review' ELSE e.kind END":"e.kind")},e.seq,{(clock?"c.at":"NULL")}
            FROM events e {(reviews?"LEFT JOIN task_reviews r ON r.request=e.seq":"")} {(clock?"LEFT JOIN event_clock c ON c.seq=e.seq":"")}
            WHERE {filter} AND (e.kind IN ('assigned','claimed','completed','previous_delivery') {(reviews?"OR r.request IS NOT NULL":"")})
            ORDER BY e.seq
            """,r=>new Milestone(r.GetString(0),r.GetString(1),new(r.GetInt64(2),r[3] is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms):null)),
            id is null?[]:[deps.Length==0?id:JsonSerializer.Serialize(deps.Append(id))]).ToLookup(e=>e.Task);
    }

    private static List<ProjectEvent> Notes(SqliteTransaction tx) =>
        Select(tx,$"SELECT {EventFields},{EventEvidence} FROM events WHERE kind='note' ORDER BY seq",ReadEvent);
    private static long Revision(SqliteTransaction tx) => (long)Scalar(tx,"SELECT COALESCE(MAX(seq),0) FROM events")!;
    internal bool RecordNativeAction(string actor,string lead,string action)=>Write(tx=>
    {
        var running=Select(tx,"SELECT id FROM tasks WHERE state='running' AND assignee=$p0 LIMIT 2",r=>r.GetString(0),actor);
        if (running.Count!=1) return false;
        string task=running[0];
        if ((string?)Scalar(tx,"SELECT CASE WHEN kind='native_action' THEN body END FROM events WHERE task=$p0 ORDER BY seq DESC LIMIT 1",task)==action)
            return false;
        Event(tx,"native_action",actor,lead,task,null,action);
        return true;
    });
    private static bool Finished(SqliteTransaction tx) => HasRow(tx,
        "SELECT 1 FROM plan WHERE id=1 AND NOT EXISTS(SELECT 1 FROM tasks WHERE state!='done')");
    internal bool Finished() => Read(Finished);
    internal long ReturnSignal(string owner) => Read(tx=>(long)Scalar(tx,"""
        SELECT COALESCE(MAX(seq),0) FROM events WHERE actor!=$p0 AND
        (kind='completed' OR (kind IN ('question','answer','block_update','message') AND recipient=$p0)) AND
        seq>COALESCE((SELECT ack FROM members WHERE name=$p0),0) AND
        seq>COALESCE((SELECT MAX(seq) FROM events WHERE actor=$p0 AND kind='completed'),0)
        """,owner)!);
    internal (List<WorkStatus>,OriginalHandoff,RunActivity) DispatchWork(DraftContent approved) => Read(tx =>
    {
        var (work,activity)=BoardView(tx,approved.Coordinator);
        var byId=work.ToDictionary(w=>w.Task.Id);
        var members=activity.Members.ToDictionary(m=>m.Name,m=>m.Host);
        var completed=Select(tx,"SELECT task,actor,seq FROM events WHERE kind='completed' ORDER BY seq",
            r=>new { Task=r.GetString(0), Actor=r.GetString(1), Seq=r.GetInt64(2) }).ToDictionary(e=>e.Task);
        OwnerSubmission Submission(WorkItem item, bool original)
        {
            var delivery=completed.GetValueOrDefault(item.Id);
            string owner=item.Assignee;
            string host=owner==approved.Coordinator ? approved.CoordinatorHost :
                original ? approved.Target(owner).Host :
                approved.Targets.FirstOrDefault(t=>t.Agent==owner)?.Host ?? members.GetValueOrDefault(owner,"unbound");
            return new(item.Id,owner,host,byId.GetValueOrDefault(item.Id)?.State ?? "missing",
                delivery?.Actor,delivery is null?null:members.GetValueOrDefault(delivery.Actor),delivery?.Seq);
        }
        var extra = work.Select(w => w.Task.Id).Except(approved.Tasks.Select(t => t.Id)).ToArray();
        var handoff = new OriginalHandoff(approved.Tasks.Select(t => Submission(t,true)).ToList(), extra) {
            AdditionalSubmissions = extra.Select(id => Submission(byId[id].Task,false)).ToList()
        };
        return (work, handoff, activity);
    });

    internal ProjectView Snapshot(string actor) => Read(tx =>
    {
        var (tasks,activity)=BoardView(tx,actor);
        return new ProjectView(Plan(tx),Revision(tx),activity.Members,tasks,Notes(tx),
            activity.Questions.Select(q=>q.Question).ToList(),activity);
    });

    private static void RequireRecipient(SqliteTransaction tx, string name) =>
        RejectInputIf(!HasRow(tx,"SELECT 1 FROM members WHERE name=$p0 UNION ALL SELECT 1 FROM tasks WHERE assignee=$p0 LIMIT 1",name),
            "收件人需要是已加入的成员或计划中已分工的负责人。");

    internal long Send(string actor, string key, string text, string? recipient, string? task,TaskEvidence? evidence=null)
    {
        key = Name(key); Body(text);
        if (recipient is not null) recipient = Name(recipient);
        if (task is not null) task = Name(task);
        var data=EvidenceJson(evidence,false);
        return Write(tx =>
        {
            RequirePlan(tx);
            if (data is not null) CurrentTask(tx,task ?? throw new ArgumentException("原作者的交付记录需指定 taskId。"),actor);
            string kind = recipient is null ? "note" : "message";
            var previous = Select(tx,$"SELECT {EventFields} FROM events WHERE actor=$p0 AND reference=$p1 AND kind IN ('note','message')",
                ReadEvent,actor,key).SingleOrDefault();
            if (previous is not null)
            {
                RejectStateIf(previous.Kind != kind || previous.Text != text || previous.To != recipient || previous.TaskId != task,
                    "相同消息编号已用于不同内容。");
                CheckEvidenceRetry(tx,previous.Seq,data);
                return previous.Seq;
            }
            if (recipient is not null) RequireRecipient(tx,recipient);
            CheckFileHandoff(tx,text);
            RejectInputIf(task is not null && !HasRow(tx,"SELECT 1 FROM tasks WHERE id=$p0",task), "未找到引用的任务。");
            return Event(tx,kind,actor,recipient,task,key,text,data);
        });
    }

    internal long RequestRework(string actor,string task,long completionEvent,string feedback) =>
        WriteValidated(Body(feedback),(tx,feedback) =>
        {
            RejectStateIf(RequirePlan(tx).Owner!=actor, "请由原计划协调者退回任务。");
            CheckFileHandoff(tx,feedback);
            var old=Select(tx,"SELECT r.task,r.request,e.body FROM task_reviews r JOIN events e ON e.seq=r.request WHERE r.completion=$p0",
                r=>(Task:r.GetString(0),Request:r.GetInt64(1),Feedback:r.GetString(2)),completionEvent).SingleOrDefault();
            if (old.Request!=0)
            {
                RejectStateIf(old.Task!=task || old.Feedback!=feedback, "这次交付已有不同反馈，请查看最近交付。");
                return old.Request;
            }
            var row=CurrentTask(tx,task,actor,review:true);
            RejectStateIf(row.State!="done" || !HasRow(tx,"SELECT 1 FROM events WHERE seq=$p0 AND task=$p1 AND kind='completed' AND actor=$p2",
                completionEvent,task,row.Owner), "请针对原负责人最近一次实际交付提交反馈。");
            // Keep the original sequence, author, timestamp, text and evidence. Older readers expect one current completion.
            Execute(tx,"UPDATE events SET kind='previous_delivery' WHERE seq=$p0",completionEvent);
            Execute(tx,"UPDATE tasks SET state='queued',result=NULL WHERE id=$p0",task);
            long request=Event(tx,"message",actor,row.Owner,task,null,feedback);
            Execute(tx,"INSERT INTO task_reviews(completion,task,request) VALUES($p0,$p1,$p2)",completionEvent,task,request);
            return request;
        });

    internal string Finish(string actor, string task, string result,TaskEvidence? evidence=null,long? reworkEvent=null) =>
        WriteValidated((Body(result),EvidenceJson(evidence,true)),(tx,delivery) =>
        {
            var (result,data)=delivery;
            var row = CurrentTask(tx,task,actor);
            RejectStateIf(LatestReview(tx,task)?.RequestEvent!=reworkEvent,
                "返工交付必须带当前 work_next.assignment.rework.requestEvent，原交付不会覆盖新一轮。");
            if (row.State == "done" && row.Result == result)
            {
                long seq=(long)Scalar(tx,"SELECT seq FROM events WHERE kind='completed' AND task=$p0",task)!;
                CheckEvidenceRetry(tx,seq,data);
                return "done";
            }
            RejectStateIf(row.State != "running", "只有已领取且仍在执行的任务可以提交结果。");
            CheckFileHandoff(tx,result);
            Execute(tx,"UPDATE tasks SET state='done',result=$p1 WHERE id=$p0",task,result);
            Event(tx,"completed",actor,null,task,null,result,data);
            return "done";
        });

    internal string Block(string actor, string task, string id, string to, string question)
    {
        id = Name(id); to = Name(to); Body(question);
        RejectInputIf(actor == to, "请将问题交给另一位能回答的成员。");
        return Write(tx =>
        {
            var row = CurrentTask(tx,task,actor);
            if (Question(tx,id) is {} prior)
            {
                RejectStateIf(prior != new WorkQuestion(id,task,actor,to,question,prior.Answer),
                    "问题编号已用于另一条提问。");
                return prior.Answer is null ? "blocked" : "answered";
            }
            RejectStateIf(row.State != "running", "请先领取该任务，再报告阻塞。");
            CheckFileHandoff(tx,question);
            RequireRecipient(tx,to);
            Execute(tx,"INSERT INTO questions(id,task,asker,recipient,question) VALUES($p0,$p1,$p2,$p3,$p4)",id,task,actor,to,question);
            Execute(tx,"UPDATE tasks SET state='blocked' WHERE id=$p0",task);
            Event(tx,"question",actor,to,task,id,question);
            return "blocked";
        });
    }

    internal string Answer(string actor, string id, string answer, bool resolved=true) =>
        WriteValidated(Body(answer),(tx,answer) =>
        {
            var question = Question(tx,id) ?? throw new ArgumentException("未找到此问题。");
            RejectStateIf(question.To != actor, "此问题发给了另一位成员。");
            if (!resolved && HasRow(tx,"SELECT 1 FROM events WHERE task=$p0 AND reference=$p1 AND kind='block_update' AND body=$p2",
                question.TaskId,id,answer)) return question.Answer is null ? "blocked" : "answered";
            if (question.Answer is not null)
            {
                RejectStateIf(!resolved, "该问题已答复。新的阻塞应由负责人在原任务上登记。");
                RejectStateIf(question.Answer != answer, "此问题已有不同答复。");
                return "answered";
            }
            CheckFileHandoff(tx,answer);
            if (resolved) Execute(tx,"""
                UPDATE questions SET answer=$p1 WHERE id=$p0;
                UPDATE tasks SET state='queued' WHERE id=$p2 AND state='blocked'
                """,id,answer,question.TaskId);
            Event(tx,resolved?"answer":"block_update",actor,question.AskedBy,question.TaskId,id,answer);
            return resolved ? "answered" : "blocked";
        });

    internal string Defer(string actor, string task, string[] needs)
    {
        RejectInputIf(needs is not { Length: > 0 }, "需要至少一个所等待的任务号。");
        var ids = needs.Select(Name).Distinct(StringComparer.Ordinal).ToArray();
        return Write(tx =>
        {
            var row = CurrentTask(tx,task,actor);
            var additions=ids.Except(JsonSerializer.Deserialize<string[]>(row.Dependencies)!).ToArray();
            if (additions.Length==0) return row.State;
            RejectStateIf(row.State != "running", "请在执行任务时登记新增依赖。");
            // Check the prefix before the first missing task, as in an ordered insert. Either failure rolls back the batch.
            var inserted=Select(tx,"""
                INSERT INTO deps(task,needs,initial) SELECT $p0,value,0 FROM json_each($p1)
                WHERE value IN (SELECT id FROM tasks) RETURNING needs
                """,r=>r.GetString(0),task,JsonSerializer.Serialize(additions)).ToHashSet();
            RejectStateIf(HasRow(tx,"""
                WITH RECURSIVE ancestors(id) AS (SELECT value FROM json_each($p1) UNION SELECT d.needs FROM deps d JOIN ancestors a ON d.task=a.id)
                SELECT 1 FROM ancestors WHERE id=$p0
                """,task,JsonSerializer.Serialize(additions.TakeWhile(inserted.Contains))), "新增依赖会形成环。");
            RejectInputIf(inserted.Count!=additions.Length, "依赖任务不存在。");
            if (Execute(tx,$"UPDATE tasks AS t SET state='queued' WHERE id=$p0 AND EXISTS({UnfinishedParent})",task)==0)
                return "running";
            Event(tx,"waiting",actor,actor,task,null,string.Join(", ",ids));
            return "queued";
        });
    }

    internal WorkTurn Next(string actor, long? after) => Write(tx =>
    {
        Contact(tx,actor);
        long high = Revision(tx);
        long saved = (long)Scalar(tx,"SELECT ack FROM members WHERE name=$p0",actor)!;
        RejectInputIf(after < 0 || after > high, "游标超出项目事件范围。");
        long start = after ?? saved;
        if (start > saved) Execute(tx,"UPDATE members SET ack=$p1 WHERE name=$p0",actor,start);

        // Resume before claiming. Read the selected task and its dependencies together in dependency order.
        var next=TaskRows(tx,$"WHERE id=({NextTask})",actor).SingleOrDefault();
        WorkPacket? packet = null;
        if (next is not null)
        {
            string id=next.Task.Id;
            if (next.State=="queued")
            {
                Execute(tx,"UPDATE tasks SET state='running' WHERE id=$p0",id);
                high=Event(tx,"claimed",actor,actor,id,null,"running");
            }
            var work = WorkResults(tx,next);
            packet = new(work[0],RequirePlan(tx),Notes(tx),work[1..],
                Select(tx,$"SELECT {QuestionFields} FROM questions WHERE task=$p0 ORDER BY rowid",ReadQuestion,id))
                { Rework=LatestReview(tx,id) };
        }
        var events = Select(tx,$"""
            SELECT {EventFields},{EventEvidence} FROM events WHERE seq>$p0 AND
            (recipient=$p1 OR (recipient IS NULL AND actor!=$p1)) ORDER BY seq LIMIT 64
            """,ReadEvent,start,actor);
        long cursor = events.Count == 64 ? events[^1].Seq : high;
        string status = next is not null ? next.State=="queued" ? "work" : "resume" :
            events.Count > 0 ? "events" : Finished(tx) ? "complete" : "idle";
        return new WorkTurn(status,cursor,packet,events);
    });
}
