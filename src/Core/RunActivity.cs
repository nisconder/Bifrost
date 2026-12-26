namespace HarnessBridge;

public sealed record ArtifactFile(string Path,string Sha256);
public sealed record TaskEvidence(ArtifactFile[]? Files=null,bool FinishPermissionDenied=false);
public sealed record HandoffEvent(long Sequence,string TaskId,string Owner,string Host,string Tool,TaskEvidence Evidence);
public sealed record QuestionProgress(WorkQuestion Question,long QuestionEvent,long? AnswerEvent,bool AnswerAcknowledged);
public sealed record RunActivity(List<AgentRole> Members,List<QuestionProgress> Questions,List<ProjectEvent> RecentMessages,
    List<HandoffEvent> Handoffs,string[] AwaitingFinishPermission)
{
    public List<ObservedWork> LastActions { get; init; }=[];
    public List<DeliveryVersion> Revisions { get; init; }=[];
}
public sealed record ObservedWork(string TaskId,string Actor,string Kind,long Event,DateTimeOffset? At,string Detail);
public sealed record DeliveryVersion(string TaskId,long Event,string Owner,string Result,TaskEvidence? Evidence,TaskReview? Review);

internal sealed partial class ProjectStore
{
    private static string? EvidenceJson(TaskEvidence? evidence,bool finish)
    {
        if (evidence is null) return null;
        RejectInputIf(finish && evidence.FinishPermissionDenied, "成功提交结果与结项权限被拒不能同时登记。");
        var files=new List<ArtifactFile>();
        foreach (var file in evidence.Files ?? [])
        {
            RejectInputIf(file is null || string.IsNullOrWhiteSpace(file.Path) || !Path.IsPathFullyQualified(file.Path) ||
                file.Path.Any(char.IsControl) || file.Sha256 is not {Length:64} || !file.Sha256.All(Uri.IsHexDigit),
                "每份文件需要绝对路径及 64 位 SHA-256。");
            files.Add(new(file.Path,file.Sha256.ToLowerInvariant()));
        }
        RejectInputIf(files.Count>0 && files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Count,
            "同一次交付不能重复登记相同文件。");
        if (files.Count==0 && !evidence.FinishPermissionDenied) return null;
        return JsonSerializer.Serialize(new TaskEvidence(files.OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray(),evidence.FinishPermissionDenied));
    }

    private static void CheckEvidenceRetry(SqliteTransaction tx,long seq,string? data) =>
        RejectStateIf((string?)Scalar(tx,"SELECT data FROM delivery_evidence WHERE seq=$p0",seq)!=data, "原交付已有不同的文件或权限记录。新版本请使用新的消息编号。");

    private static ObservedWork ReadAction(SqliteDataReader r) =>
        new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.IsDBNull(4)?null:Timestamp(r,4),r.GetString(5));

    internal static List<AgentRole> Members(SqliteTransaction tx) =>
        Select(tx,"SELECT name,host FROM members ORDER BY name",r=>new AgentRole(r.GetString(0),r.GetString(1)));

    private static (List<WorkStatus>,RunActivity,List<Milestone>) BoardView(SqliteTransaction tx,string lead)
    {
        var open=new Dictionary<string,long>();
        var schema=Select(tx,"SELECT name,MAX(type='table') FROM sqlite_master WHERE name IN ('task_reviews','delivery_evidence','event_clock') GROUP BY name",
            r=>(r.GetString(0),r.GetBoolean(1))).ToDictionary();
        var (tasks,events)=WorkResults(tx,schema:schema,open:open);
        var members=Members(tx);
        var questions=Select(tx,"""
            SELECT q.id,q.task,q.asker,q.recipient,q.question,q.answer,asked.seq,reply.seq,
                COALESCE(m.ack>=reply.seq OR EXISTS(SELECT 1 FROM events c WHERE c.kind='claimed'
                    AND c.actor=q.asker AND c.task=q.task AND c.seq>reply.seq),0)
            FROM questions q JOIN events asked ON asked.kind='question' AND asked.reference=q.id
            LEFT JOIN events reply ON reply.kind='answer' AND reply.reference=q.id
            LEFT JOIN members m ON m.name=q.asker
            WHERE q.asker=$p0 OR q.recipient=$p0 ORDER BY asked.seq
            """,r=>new QuestionProgress(ReadQuestion(r),r.GetInt64(6),r.IsDBNull(7)?null:r.GetInt64(7),r.GetBoolean(8)),lead);
        var messages=Select(tx,"""
            SELECT seq,kind,actor,recipient,task,reference,substr(body,1,600) FROM events
            WHERE kind IN ('note','message') AND (recipient IS NULL OR recipient=$p0 OR actor=$p0)
            ORDER BY seq DESC LIMIT 32
            """,ReadEvent,lead);
        messages.Reverse();
        bool hasEvidence=schema.ContainsKey("delivery_evidence");
        var evidence=!hasEvidence ? [] : Select(tx,"""
                SELECT e.seq,e.task,e.actor,m.host,e.kind,d.data FROM delivery_evidence d JOIN events e ON e.seq=d.seq
                JOIN members m ON m.name=e.actor
                WHERE e.recipient IS NULL OR e.recipient=$p0 OR e.actor=$p0 ORDER BY e.seq
                """,r=>new HandoffEvent(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),
                    r.GetString(4) is "completed" or "previous_delivery"?"work_finish":"project_send",ReadEvidence(r,5)!),lead);
        string stamp=schema.ContainsKey("event_clock")?"(SELECT at FROM event_clock WHERE seq=e.seq)":"NULL";
        var actions=Select(tx,$"""
            SELECT e.task,e.actor,e.kind,e.seq,{stamp},substr(e.body,1,220) FROM events e JOIN
              (SELECT task,MAX(seq) AS seq FROM events WHERE task IS NOT NULL AND (recipient IS NULL OR recipient=$p0 OR actor=$p0
                OR kind IN ('assigned','claimed','completed')) GROUP BY task) last ON e.seq=last.seq
            """,ReadAction,lead);
        var history=!schema.ContainsKey("task_reviews") ? [] : Select(tx,$"""
                SELECT e.task,e.seq,e.actor,e.body,{(hasEvidence?"(SELECT data FROM delivery_evidence WHERE seq=e.seq)":"NULL")},r.request,msg.body FROM events e
                LEFT JOIN task_reviews r ON r.completion=e.seq
                LEFT JOIN events msg ON msg.seq=r.request WHERE e.kind IN ('completed','previous_delivery')
                AND EXISTS(SELECT 1 FROM task_reviews t WHERE t.task=e.task) ORDER BY e.seq
                """,r=>new DeliveryVersion(r.GetString(0),r.GetInt64(1),r.GetString(2),r.GetString(3),
                    ReadEvidence(r,4),
                    r.IsDBNull(5)?null:new(r.GetInt64(1),r.GetInt64(5),r.GetString(6))));
        var pending=evidence.Where(e=>e.Evidence.FinishPermissionDenied &&
            open.TryGetValue(e.TaskId,out long since) && e.Sequence>since).Select(e=>e.TaskId).Distinct().ToArray();
        return (tasks,new(members,questions,messages,evidence,pending) {LastActions=actions,Revisions=history},events);
    }
}
