using Microsoft.Data.Sqlite;
using static HarnessBridge.SqliteStore;

namespace HarnessBridge;

public sealed class MailStore
{
    private const string Fields = "incoming, message_id, task_id, body, reply, state, created, context_id, updated";
    private readonly SqliteStore store;
    private static string NowUtc => DateTimeOffset.UtcNow.ToString("O");

    public MailStore(string path)
    {
        store = new(path);
        store.Initialize("""
            CREATE TABLE IF NOT EXISTS mail (
                incoming INTEGER NOT NULL, message_id TEXT NOT NULL, task_id TEXT, body TEXT NOT NULL,
                reply TEXT, state TEXT NOT NULL, created TEXT NOT NULL, context_id TEXT NOT NULL,
                updated TEXT NOT NULL, seen INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(incoming, message_id), UNIQUE(incoming, task_id)
            );
            CREATE INDEX IF NOT EXISTS mail_state ON mail(incoming, state, seen);
            CREATE INDEX IF NOT EXISTS mail_updated ON mail(updated DESC, task_id) WHERE incoming=1;
            """);
    }

    private static List<BridgeMessage> Rows(SqliteTransaction tx, string condition, params object?[] values) =>
        Select(tx, $"SELECT {Fields} FROM mail {condition}", r => new BridgeMessage(
            r.GetBoolean(0), r.GetString(1), Optional(r,2), r.GetString(3), Optional(r,4),
            r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8)), values);

    public BridgeMessage Register(bool incoming, string messageId, string body, string? contextId = null)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Length > 160) throw new ArgumentException("消息编号无效。");
        if (string.IsNullOrWhiteSpace(body)) throw new ArgumentException("请填写消息正文。");
        string now = NowUtc;
        return store.InTransaction(tx =>
        {
            Execute(tx, """
                INSERT INTO mail (incoming,message_id,task_id,body,state,created,updated,context_id)
                VALUES ($p0,$p1,$p2,$p3,$p4,$p5,$p5,$p6)
                ON CONFLICT(incoming,message_id) DO NOTHING
                """, incoming, messageId, incoming ? Guid.NewGuid().ToString("N") : null, body,
                incoming ? Delivery.Delivered : Delivery.Uncertain, now, contextId ?? (incoming ? Guid.NewGuid().ToString("N") : ""));
            var saved = Rows(tx, "WHERE incoming=$p0 AND message_id=$p1", incoming, messageId).Single();
            if (saved.Body != body || contextId is not null && saved.ContextId != contextId)
                throw new ArgumentException("相同 messageId 的内容或上下文不同。");
            return saved;
        });
    }

    private static BridgeMessage? Incoming(SqliteTransaction tx, string id) =>
        Rows(tx, "WHERE incoming=1 AND task_id=$p0", id).SingleOrDefault();

    public BridgeMessage? IncomingTask(string id) => store.InTransaction(tx => Incoming(tx,id), true);

    public void SetDelivery(string messageId, string state, string? taskId = null, string? contextId = null) =>
        store.InTransaction(tx => Execute(tx, """
            UPDATE mail SET state=$p0, task_id=$p1, context_id=COALESCE($p2,context_id), updated=$p3
            WHERE incoming=0 AND message_id=$p4 AND task_id IS NULL
            """, state, taskId, contextId, NowUtc, messageId));

    private static int RecordReply(SqliteTransaction tx, bool incoming, string id, string body) =>
        Execute(tx, """
            UPDATE mail SET reply=$p0, state='replied', updated=$p1
            WHERE incoming=$p2 AND task_id=$p3 AND reply IS NULL
            """, body, NowUtc, incoming, id);

    public BridgeMessage Reply(string taskId, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) throw new ArgumentException("回复不能为空。");
        return store.InTransaction(tx =>
        {
            RecordReply(tx, true, taskId, body);
            var saved = Incoming(tx, taskId) ?? throw new ArgumentException("未找到本端任务。");
            if (saved.Reply != body) throw new InvalidOperationException("此任务已有另一条回复。");
            return saved;
        });
    }

    public void SaveResult(string taskId, string body) =>
        store.InTransaction(tx => RecordReply(tx, false, taskId, body));

    public List<BridgeMessage> PendingOutgoing() =>
        store.InTransaction(tx => Rows(tx, "WHERE incoming=0 AND state='delivered' ORDER BY created"), true);

    public Mailbox ReadInbox(string? peerNotice) => store.InTransaction(tx =>
    {
        const string unseen = "incoming=0 AND state='replied' AND seen=0";
        var rows = Rows(tx, $"WHERE (incoming=1 AND reply IS NULL) OR ({unseen}) ORDER BY created");
        Execute(tx, $"UPDATE mail SET seen=1 WHERE {unseen}");
        return new Mailbox(rows.Where(m => m.Incoming).ToList(), rows.Where(m => !m.Incoming).ToList(), peerNotice);
    });

    public List<BridgeMessage> History() =>
        store.InTransaction(tx => Rows(tx, "ORDER BY created DESC, message_id DESC"), true);

    internal (List<BridgeMessage> Rows, int Total) IncomingPage(
        string? contextId, bool? replied, DateTimeOffset? after, int offset, int size) => store.InTransaction(tx =>
    {
        // Count and page must share a snapshot, even past the last page. Timestamps are stored in UTC.
        const string filter = """
            WHERE incoming=1 AND ($p0 IS NULL OR context_id=$p0)
                AND ($p1 IS NULL OR (reply IS NOT NULL)=$p1) AND ($p2 IS NULL OR updated>$p2)
            """;
        object?[] args = [contextId, replied, after?.ToUniversalTime().ToString("O")];
        int total = Convert.ToInt32(Scalar(tx, $"SELECT COUNT(*) FROM mail {filter}", args));
        return (Rows(tx, $"{filter} ORDER BY updated DESC, task_id LIMIT $p3 OFFSET $p4", [..args, size, offset]), total);
    }, true);
}
