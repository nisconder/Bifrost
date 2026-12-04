using System.Text.Json;
using Microsoft.Data.Sqlite;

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
        if (finish && evidence.FinishPermissionDenied)
            throw new ArgumentException("成功提交结果与结项权限被拒不能同时登记。");
        var files=new List<ArtifactFile>();
        foreach (var file in evidence.Files ?? [])
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path) || !Path.IsPathFullyQualified(file.Path) ||
                file.Path.Any(char.IsControl) || file.Sha256 is not {Length:64} || !file.Sha256.All(Uri.IsHexDigit))
                throw new ArgumentException("每份文件需要绝对路径及 64 位 SHA-256。");
            files.Add(new(file.Path,file.Sha256.ToLowerInvariant()));
        }
        if (files.Count>0 && files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Count)
            throw new ArgumentException("同一次交付不能重复登记相同文件。");
        if (files.Count==0 && !evidence.FinishPermissionDenied) return null;
        return JsonSerializer.Serialize(new TaskEvidence(files.OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray(),evidence.FinishPermissionDenied));
    }

    private static void CheckEvidenceRetry(SqliteTransaction tx,long seq,string? data)
    {
        if ((string?)Scalar(tx,"SELECT data FROM delivery_evidence WHERE seq=$p0",seq)!=data)
            throw new InvalidOperationException("原交付已有不同的文件或权限记录。新版本请使用新的消息编号。");
    }

    private static void SaveEvidence(SqliteTransaction tx,long seq,string? data)
    {
        if (data is not null) Execute(tx,"INSERT INTO delivery_evidence(seq,data) VALUES($p0,$p1)",seq,data);
    }

    private static RunActivity Activity(SqliteTransaction tx,string lead,List<WorkStatus> tasks)
    {
        var members=Select(tx,"SELECT name,host FROM members ORDER BY name",r=>new AgentRole(r.GetString(0),r.GetString(1)));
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
        var evidence=new List<HandoffEvent>();
        bool hasEvidence=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='delivery_evidence'") is not null;
        if (hasEvidence)
            evidence=Select(tx,"""
                SELECT e.seq,e.task,e.actor,m.host,e.kind,d.data FROM delivery_evidence d JOIN events e ON e.seq=d.seq
                JOIN members m ON m.name=e.actor
                WHERE e.recipient IS NULL OR e.recipient=$p0 OR e.actor=$p0 ORDER BY e.seq
                """,r=>new HandoffEvent(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),
                    r.GetString(4) is "completed" or "previous_delivery"?"work_finish":"project_send",JsonSerializer.Deserialize<TaskEvidence>(r.GetString(5))!),lead);
        var open=tasks.Where(t=>t.State!="done").Select(t=>t.Task.Id).ToHashSet();
        bool clocks=Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='event_clock'") is not null;
        string stamp=clocks?"(SELECT at FROM event_clock WHERE seq=e.seq)":"NULL";
        var actions=Select(tx,$"""
            SELECT e.task,e.actor,e.kind,e.seq,{stamp},substr(e.body,1,220) FROM events e JOIN
              (SELECT task,MAX(seq) AS seq FROM events WHERE task IS NOT NULL AND (recipient IS NULL OR recipient=$p0 OR actor=$p0
                OR kind IN ('assigned','claimed','completed')) GROUP BY task) last ON e.seq=last.seq
            """,r=>new ObservedWork(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),
                r.IsDBNull(4)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),r.GetString(5)),lead);
        var history=new List<DeliveryVersion>();
        if (Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='task_reviews'") is not null)
            history=Select(tx,$"""
                SELECT e.task,e.seq,e.actor,e.body,{(hasEvidence?"(SELECT data FROM delivery_evidence WHERE seq=e.seq)":"NULL")},r.request,msg.body FROM events e
                LEFT JOIN task_reviews r ON r.completion=e.seq
                LEFT JOIN events msg ON msg.seq=r.request WHERE e.kind IN ('completed','previous_delivery')
                AND EXISTS(SELECT 1 FROM task_reviews t WHERE t.task=e.task) ORDER BY e.seq
                """,r=>new DeliveryVersion(r.GetString(0),r.GetInt64(1),r.GetString(2),r.GetString(3),
                    r.IsDBNull(4)?null:JsonSerializer.Deserialize<TaskEvidence>(r.GetString(4)),
                    r.IsDBNull(5)?null:new(r.GetInt64(1),r.GetInt64(5),r.GetString(6))));
        return new RunActivity(members,questions,messages,evidence,evidence.Where(e=>e.Evidence.FinishPermissionDenied && open.Contains(e.TaskId)
            && (LatestReview(tx,e.TaskId)?.RequestEvent??0)<e.Sequence).Select(e=>e.TaskId).Distinct().ToArray())
            {LastActions=actions,Revisions=history};
    }
}
