using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HarnessBridge;

internal sealed partial class ProjectStore
{
    private static bool SourcePayload(string text) =>
        Regex.IsMatch(text,@"(?im)^\s*(?:```(?:tsx?|jsx?|css|html|csharp|python|diff|glsl|json|bash)\b|diff --git |@@ -\d|(?:export\s+(?:default\s+)?(?:function|class|const|interface|type)|import\s+(?:[\w*{]+).*?\s+from|using\s+System[.;]|#include\s*[<""]))") ||
        (text.Length>2048 && Regex.IsMatch(text,@"(?im)(?:base64[,;:]|源码.{0,12}分块|file chunk|part \d+/\d+|\n[ \t]*(?:const|function|return|export|import|class)\s)"));
    private static void CheckFileHandoff(SqliteTransaction tx,string text)
    {
        if ((text.Length>4096 || SourcePayload(text)) && Scalar(tx,"SELECT 1 FROM planned_hosts LIMIT 1") is not null)
            throw new InvalidOperationException("本工程的消息上限为 4096 个字符。源码或长正文请在获准目录保存文件，用 evidence.files 发送路径、SHA-256 和简短测试结果。写入受限时保留原任务阻塞。");
    }
    private const string EventFields = "seq,kind,actor,recipient,task,reference,body";
    private const string EventEvidence = "(SELECT data FROM delivery_evidence d WHERE d.seq=events.seq)";
    private static string? Optional(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static ProjectEvent ReadEvent(SqliteDataReader r) =>
        new(r.GetInt64(0),r.GetString(1),r.GetString(2),Optional(r,3),Optional(r,4),Optional(r,5),r.GetString(6),
            r.FieldCount>7 && !r.IsDBNull(7)?JsonSerializer.Deserialize<TaskEvidence>(r.GetString(7)):null);
    private static WorkQuestion ReadQuestion(SqliteDataReader r) =>
        new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),Optional(r,5));
    private const string QuestionFields = "id,task,asker,recipient,question,answer";

    private static TaskReview? LatestReview(SqliteTransaction tx,string id)
    {
        if (Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='task_reviews'") is null) return null;
        return Select(tx,"SELECT r.completion,r.request,e.body FROM task_reviews r JOIN events e ON e.seq=r.request WHERE r.task=$p0 ORDER BY r.request DESC LIMIT 1",
            r=>new TaskReview(r.GetInt64(0),r.GetInt64(1),r.GetString(2)),id).SingleOrDefault();
    }

    private static WorkStatus? Status(SqliteTransaction tx, string id)
    {
        var row = Select(tx,"SELECT id,assignee,instruction,acceptance,creator,state,result FROM tasks WHERE id=$p0",
            r => new WorkStatus(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)),
                r.GetString(4),r.GetString(5),Optional(r,6)),id).SingleOrDefault();
        if (row is null) return null;
        string[] deps = Select(tx,"SELECT needs FROM deps WHERE task=$p0 ORDER BY needs",r => r.GetString(0),id).ToArray();
        TaskEvidence? evidence=null;
        if (row.State=="done" && Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='delivery_evidence'") is not null &&
            Scalar(tx,"SELECT d.data FROM events e JOIN delivery_evidence d ON d.seq=e.seq WHERE e.kind='completed' AND e.task=$p0",id) is string data)
            evidence=JsonSerializer.Deserialize<TaskEvidence>(data);
        bool hasTime=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='event_clock'") is not null;
        WorkMoment? Moment(object? seq)
        {
            if (seq is not long n) return null;
            var time=hasTime?Scalar(tx,"SELECT at FROM event_clock WHERE seq=$p0",n):null;
            return new(n,time is long ms?DateTimeOffset.FromUnixTimeMilliseconds(ms):null);
        }
        long since=LatestReview(tx,id)?.RequestEvent??0;
        object? claimed=Scalar(tx,"SELECT MIN(seq) FROM events WHERE task=$p0 AND kind='claimed' AND seq>$p1",id,since);
        var ready=Scalar(tx,"""
            SELECT MAX(e.seq) FROM events e WHERE
            (e.seq=$p1 OR (e.kind='assigned' AND e.task=$p0) OR (e.kind IN ('completed','previous_delivery')
                AND EXISTS(SELECT 1 FROM deps d WHERE d.task=$p0 AND d.needs=e.task)))
            AND ($p2 IS NULL OR e.seq<$p2)
            AND ($p2 IS NOT NULL OR NOT EXISTS(SELECT 1 FROM deps d JOIN tasks parent ON parent.id=d.needs WHERE d.task=$p0 AND parent.state!='done'))
            """,id,since,claimed);
        var timing=new WorkTiming(Moment(ready),Moment(claimed),
            Moment(Scalar(tx,"SELECT MAX(seq) FROM events WHERE task=$p0 AND kind='completed'",id)));
        return row with { Task = row.Task with { DependsOn = deps },Evidence=evidence,Timing=timing };
    }

    private static WorkStatus Owned(SqliteTransaction tx, string id, string actor)
    {
        var row = Status(tx,id) ?? throw new ArgumentException("未找到任务。");
        if (row.Task.Assignee != actor) throw new InvalidOperationException("只有这项任务的负责人能变更其状态。");
        return row;
    }

    private static List<ProjectEvent> Notes(SqliteTransaction tx) =>
        Select(tx,$"SELECT {EventFields},{EventEvidence} FROM events WHERE kind='note' ORDER BY seq",ReadEvent);
    private static long Revision(SqliteTransaction tx) => (long)Scalar(tx,"SELECT COALESCE(MAX(seq),0) FROM events")!;
    internal bool RecordNativeAction(string actor,string lead,string action)=>InTransaction(tx=>
    {
        var running=Select(tx,"SELECT id FROM tasks WHERE state='running' AND assignee=$p0 LIMIT 2",r=>r.GetString(0),actor);
        if (running.Count!=1) return false;
        string task=running[0];
        if ((string?)Scalar(tx,"SELECT CASE WHEN kind='native_action' THEN body END FROM events WHERE task=$p0 ORDER BY seq DESC LIMIT 1",task)==action)
            return false;
        Event(tx,"native_action",actor,lead,task,null,action);
        return true;
    });
    internal bool Finished() => InTransaction(tx => Scalar(tx,
        "SELECT 1 FROM plan WHERE id=1 AND NOT EXISTS(SELECT 1 FROM tasks WHERE state!='done')") is not null,true);
    internal long ReturnSignal(string owner) => InTransaction(tx=>(long)Scalar(tx,"""
        SELECT COALESCE(MAX(seq),0) FROM events WHERE actor!=$p0 AND
        (kind='completed' OR (kind IN ('question','answer','block_update','message') AND recipient=$p0)) AND
        seq>COALESCE((SELECT ack FROM members WHERE name=$p0),0) AND
        seq>COALESCE((SELECT MAX(seq) FROM events WHERE actor=$p0 AND kind='completed'),0)
        """,owner)!,true);
    private static List<WorkStatus> WorkResults(SqliteTransaction tx) =>
        Select(tx,"SELECT id FROM tasks ORDER BY rowid",r=>r.GetString(0)).Select(id=>Status(tx,id)!).ToList();
    internal (List<WorkStatus>,OriginalHandoff,RunActivity) DispatchWork(DraftContent approved) => InTransaction(tx =>
    {
        var work=WorkResults(tx);
        var byId=work.ToDictionary(w=>w.Task.Id);
        var completed=Select(tx,"""
            SELECT e.task,e.actor,m.host,e.seq FROM events e LEFT JOIN members m ON m.name=e.actor
            WHERE e.kind='completed' ORDER BY e.seq
            """,r=>new { Task=r.GetString(0), Actor=r.GetString(1), Host=Optional(r,2), Seq=r.GetInt64(3) })
            .ToDictionary(e=>e.Task);
        var receipts=new List<OwnerSubmission>();
        foreach (var item in approved.Tasks)
        {
            var receipt=completed.GetValueOrDefault(item.Id);
            string host=item.Assignee==approved.Coordinator?approved.CoordinatorHost:approved.Targets.Single(t=>t.Agent==item.Assignee).Host;
            receipts.Add(new(item.Id,item.Assignee,host,
                byId.GetValueOrDefault(item.Id)?.State??"missing",receipt?.Actor,receipt?.Host,receipt?.Seq));
        }
        var extra=work.Select(w=>w.Task.Id).Except(approved.Tasks.Select(t=>t.Id)).ToArray();
        var added=new List<OwnerSubmission>();
        foreach (string id in extra)
        {
            var row=byId[id];
            string owner=row.Task.Assignee;
            var receipt=completed.GetValueOrDefault(id);
            string host=owner==approved.Coordinator?approved.CoordinatorHost:
                approved.Targets.FirstOrDefault(t=>t.Agent==owner)?.Host ??
                (string?)Scalar(tx,"SELECT host FROM members WHERE name=$p0",owner)??"unbound";
            added.Add(new(id,owner,host,row.State,receipt?.Actor,receipt?.Host,receipt?.Seq));
        }
        return (work,new OriginalHandoff(receipts,extra){AdditionalSubmissions=added},Activity(tx,approved.Coordinator,work));
    },true);

    internal ProjectView Snapshot(string actor) => InTransaction(tx =>
    {
        var tasks=WorkResults(tx);
        var activity=Activity(tx,actor,tasks);
        return new ProjectView(Plan(tx),Revision(tx),activity.Members,tasks,Notes(tx),
            activity.Questions.Select(q=>q.Question).ToList(),activity);
    },true);

    private static void RequireRecipient(SqliteTransaction tx, string name)
    {
        if (Scalar(tx,"SELECT 1 FROM members WHERE name=$p0 UNION ALL SELECT 1 FROM tasks WHERE assignee=$p0 LIMIT 1",name) is null)
            throw new ArgumentException("收件人需要是已加入的成员或计划中已分工的负责人。");
    }

    internal long Send(string actor, string key, string text, string? recipient, string? task,TaskEvidence? evidence=null)
    {
        key = Name(key); Body(text);
        if (recipient is not null) recipient = Name(recipient);
        if (task is not null) task = Name(task);
        var data=EvidenceJson(evidence,false);
        return InTransaction(tx =>
        {
            RequirePlan(tx);
            if (data is not null) Owned(tx,task ?? throw new ArgumentException("原作者的交付记录需指定 taskId。"),actor);
            string kind = recipient is null ? "note" : "message";
            var previous = Select(tx,$"SELECT {EventFields} FROM events WHERE actor=$p0 AND reference=$p1 AND kind IN ('note','message')",
                ReadEvent,actor,key).SingleOrDefault();
            if (previous is not null)
            {
                if (previous.Kind != kind || previous.Text != text || previous.To != recipient || previous.TaskId != task)
                    throw new InvalidOperationException("相同消息编号已用于不同内容。");
                CheckEvidenceRetry(tx,previous.Seq,data);
                return previous.Seq;
            }
            if (recipient is not null) RequireRecipient(tx,recipient);
            CheckFileHandoff(tx,text);
            if (task is not null && Scalar(tx,"SELECT 1 FROM tasks WHERE id=$p0",task) is null) throw new ArgumentException("未找到引用的任务。");
            Event(tx,kind,actor,recipient,task,key,text);
            long seq=Revision(tx);
            SaveEvidence(tx,seq,data);
            return seq;
        });
    }

    internal long RequestRework(string actor,string task,long completionEvent,string feedback)
    {
        Body(feedback);
        return InTransaction(tx=>
        {
            if (RequirePlan(tx).Owner!=actor) throw new InvalidOperationException("请由原计划协调者退回任务。");
            CheckFileHandoff(tx,feedback);
            var old=Select(tx,"SELECT r.task,r.request,e.body FROM task_reviews r JOIN events e ON e.seq=r.request WHERE r.completion=$p0",
                r=>(Task:r.GetString(0),Request:r.GetInt64(1),Feedback:r.GetString(2)),completionEvent).SingleOrDefault();
            if (old.Request!=0)
            {
                if (old.Task!=task || old.Feedback!=feedback) throw new InvalidOperationException("这次交付已有不同反馈，请查看最近交付。");
                return old.Request;
            }
            var row=Status(tx,task)??throw new ArgumentException("未找到原任务。");
            if (row.State!="done" || Scalar(tx,"SELECT 1 FROM events WHERE seq=$p0 AND task=$p1 AND kind='completed' AND actor=$p2",
                completionEvent,task,row.Task.Assignee) is null)
                throw new InvalidOperationException("请针对原负责人最近一次实际交付提交反馈。");
            // Keep the original sequence, author, timestamp, text and evidence. Older readers expect one current completion.
            Execute(tx,"UPDATE events SET kind='previous_delivery' WHERE seq=$p0",completionEvent);
            Execute(tx,"UPDATE tasks SET state='queued',result=NULL WHERE id=$p0",task);
            Event(tx,"message",actor,row.Task.Assignee,task,null,feedback);
            long request=Revision(tx);
            Execute(tx,"INSERT INTO task_reviews(completion,task,request) VALUES($p0,$p1,$p2)",completionEvent,task,request);
            return request;
        });
    }

    internal string Finish(string actor, string task, string result,TaskEvidence? evidence=null,long? reworkEvent=null)
    {
        Body(result);
        var data=EvidenceJson(evidence,true);
        return InTransaction(tx =>
        {
            var row = Owned(tx,task,actor);
            if (LatestReview(tx,task)?.RequestEvent!=reworkEvent)
                throw new InvalidOperationException("返工交付必须带当前 work_next.assignment.rework.requestEvent，原交付不会覆盖新一轮。");
            if (row.State == "done" && row.Result == result)
            {
                long seq=(long)Scalar(tx,"SELECT seq FROM events WHERE kind='completed' AND task=$p0",task)!;
                CheckEvidenceRetry(tx,seq,data);
                return "done";
            }
            if (row.State != "running") throw new InvalidOperationException("只有已领取且仍在执行的任务可以提交结果。");
            CheckFileHandoff(tx,result);
            Execute(tx,"UPDATE tasks SET state='done',result=$p1 WHERE id=$p0",task,result);
            Event(tx,"completed",actor,null,task,null,result);
            SaveEvidence(tx,Revision(tx),data);
            return "done";
        });
    }

    internal string Block(string actor, string task, string id, string to, string question)
    {
        id = Name(id); to = Name(to); Body(question);
        if (actor == to) throw new ArgumentException("请将问题交给另一位能回答的成员。");
        return InTransaction(tx =>
        {
            var row = Owned(tx,task,actor);
            var prior = Select(tx,$"SELECT {QuestionFields} FROM questions WHERE id=$p0",ReadQuestion,id).SingleOrDefault();
            if (prior is not null)
            {
                if (prior.TaskId != task || prior.AskedBy != actor || prior.To != to || prior.Question != question)
                    throw new InvalidOperationException("问题编号已用于另一条提问。");
                return prior.Answer is null ? "blocked" : "answered";
            }
            if (row.State != "running") throw new InvalidOperationException("请先领取该任务，再报告阻塞。");
            CheckFileHandoff(tx,question);
            RequireRecipient(tx,to);
            Execute(tx,"INSERT INTO questions(id,task,asker,recipient,question) VALUES($p0,$p1,$p2,$p3,$p4)",id,task,actor,to,question);
            Execute(tx,"UPDATE tasks SET state='blocked' WHERE id=$p0",task);
            Event(tx,"question",actor,to,task,id,question);
            return "blocked";
        });
    }

    internal string Answer(string actor, string id, string answer, bool resolved=true)
    {
        Body(answer);
        return InTransaction(tx =>
        {
            var question = Select(tx,$"SELECT {QuestionFields} FROM questions WHERE id=$p0",ReadQuestion,id).SingleOrDefault()
                ?? throw new ArgumentException("未找到此问题。");
            if (question.To != actor) throw new InvalidOperationException("此问题发给了另一位成员。");
            if (!resolved)
            {
                if (Scalar(tx,"SELECT 1 FROM events WHERE task=$p0 AND reference=$p1 AND kind='block_update' AND body=$p2",question.TaskId,id,answer) is not null)
                    return question.Answer is null ? "blocked" : "answered";
                if (question.Answer is not null) throw new InvalidOperationException("该问题已答复。新的阻塞应由负责人在原任务上登记。");
                CheckFileHandoff(tx,answer);
                Event(tx,"block_update",actor,question.AskedBy,question.TaskId,id,answer);
                return "blocked";
            }
            if (question.Answer is not null)
            {
                if (question.Answer != answer) throw new InvalidOperationException("此问题已有不同答复。");
                return "answered";
            }
            CheckFileHandoff(tx,answer);
            Execute(tx,"UPDATE questions SET answer=$p1 WHERE id=$p0",id,answer);
            Execute(tx,"UPDATE tasks SET state='queued' WHERE id=$p0 AND state='blocked'",question.TaskId);
            Event(tx,"answer",actor,question.AskedBy,question.TaskId,id,answer);
            return "answered";
        });
    }

    internal string Defer(string actor, string task, string[] needs)
    {
        if (needs is not { Length: > 0 }) throw new ArgumentException("需要至少一个所等待的任务号。");
        var ids = needs.Select(Name).Distinct(StringComparer.Ordinal).ToArray();
        return InTransaction(tx =>
        {
            var row = Owned(tx,task,actor);
            var additions = ids.Except(row.Task.DependsOn!,StringComparer.Ordinal).ToArray();
            if (additions.Length == 0) return row.State;
            if (row.State != "running") throw new InvalidOperationException("请在执行任务时登记新增依赖。");
            foreach (var id in additions)
            {
                if (Scalar(tx,"SELECT 1 FROM tasks WHERE id=$p0",id) is null) throw new ArgumentException("依赖任务不存在。");
                if (Scalar(tx,"""
                    WITH RECURSIVE ancestors(id) AS (SELECT $p0 UNION SELECT d.needs FROM deps d JOIN ancestors a ON d.task=a.id)
                    SELECT 1 FROM ancestors WHERE id=$p1 LIMIT 1
                    """,id,task) is not null) throw new InvalidOperationException("新增依赖会形成环。");
                Execute(tx,"INSERT INTO deps(task,needs,initial) VALUES($p0,$p1,0)",task,id);
            }
            if (Scalar(tx,"SELECT 1 FROM deps d JOIN tasks p ON p.id=d.needs WHERE d.task=$p0 AND p.state!='done' LIMIT 1",task) is null)
                return "running";
            Execute(tx,"UPDATE tasks SET state='queued' WHERE id=$p0",task);
            Event(tx,"waiting",actor,actor,task,null,string.Join(", ",ids));
            return "queued";
        });
    }

    internal WorkTurn Next(string actor, long? after) => InTransaction(tx =>
    {
        Contact(tx,actor);
        long high = Revision(tx);
        long saved = (long)Scalar(tx,"SELECT ack FROM members WHERE name=$p0",actor)!;
        if (after < 0 || after > high) throw new ArgumentException("游标超出项目事件范围。");
        long start = after ?? saved;
        if (start > saved) Execute(tx,"UPDATE members SET ack=$p1 WHERE name=$p0",actor,start);

        string? running = (string?)Scalar(tx,"SELECT id FROM tasks WHERE assignee=$p0 AND state='running' ORDER BY rowid LIMIT 1",actor);
        string? id = running ?? (string?)Scalar(tx,"""
            SELECT t.id FROM tasks t WHERE assignee=$p0 AND state='queued'
            AND NOT EXISTS(SELECT 1 FROM deps d JOIN tasks p ON p.id=d.needs WHERE d.task=t.id AND p.state!='done')
            ORDER BY t.rowid LIMIT 1
            """,actor);
        WorkPacket? packet = null;
        if (id is not null)
        {
            if (running is null)
            {
                Execute(tx,"UPDATE tasks SET state='running' WHERE id=$p0",id);
                Event(tx,"claimed",actor,actor,id,null,"running");
            }
            var row = Status(tx,id)!;
            packet = new(row,RequirePlan(tx),Notes(tx),row.Task.DependsOn!.Select(need => Status(tx,need)!).ToList(),
                Select(tx,$"SELECT {QuestionFields} FROM questions WHERE task=$p0 ORDER BY rowid",ReadQuestion,id))
                { Rework=LatestReview(tx,id) };
            high = Revision(tx);
        }
        var events = Select(tx,$"""
            SELECT {EventFields},{EventEvidence} FROM events WHERE seq>$p0 AND
            (recipient=$p1 OR (recipient IS NULL AND actor!=$p1)) ORDER BY seq LIMIT 64
            """,ReadEvent,start,actor);
        long cursor = events.Count == 64 ? events[^1].Seq : high;
        string status;
        if (packet is not null) status = running is null ? "work" : "resume";
        else if (events.Count != 0) status = "events";
        else if (Plan(tx) is not null && Scalar(tx,"SELECT 1 FROM tasks WHERE state!='done' LIMIT 1") is null) status = "complete";
        else status = "idle";
        return new WorkTurn(status,cursor,packet,events);
    });
}
