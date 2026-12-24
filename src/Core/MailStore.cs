using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed class MailStore
{
    private const string Fields = "incoming, message_id, task_id, body, reply, state, created, context_id, updated";
    private readonly string connectionString;

    public MailStore(string path)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString();
        using var db = Open();
        using var create = db.CreateCommand();
        create.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS mail (
                incoming INTEGER NOT NULL, message_id TEXT NOT NULL, task_id TEXT, body TEXT NOT NULL,
                reply TEXT, state TEXT NOT NULL, created TEXT NOT NULL, context_id TEXT NOT NULL,
                updated TEXT NOT NULL, seen INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(incoming, message_id), UNIQUE(incoming, task_id)
            );
            CREATE INDEX IF NOT EXISTS mail_state ON mail(incoming, state, seen);
            CREATE INDEX IF NOT EXISTS mail_updated ON mail(updated DESC, task_id) WHERE incoming=1;
            """;
        create.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using var sync = db.CreateCommand();
        sync.CommandText = "PRAGMA synchronous=FULL";
        sync.ExecuteNonQuery();
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object? Value)[] values)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static List<BridgeMessage> Rows(SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        var rows = new List<BridgeMessage>();
        while (reader.Read())
        {
            rows.Add(new(reader.GetBoolean(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8)));
        }
        return rows;
    }

    public BridgeMessage Register(bool incoming, string messageId, string body, string? contextId = null)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Length > 160) throw new ArgumentException("消息编号无效。");
        if (string.IsNullOrWhiteSpace(body)) throw new ArgumentException("请填写消息正文。");
        string now = DateTimeOffset.UtcNow.ToString("O");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var insert = Command(db, tx, """
            INSERT INTO mail (incoming,message_id,task_id,body,state,created,updated,context_id)
            VALUES ($in,$id,$task,$body,$state,$now,$now,$context)
            ON CONFLICT(incoming,message_id) DO NOTHING
            """, ("$in", incoming), ("$id", messageId), ("$body", body),
            ("$task", incoming ? Guid.NewGuid().ToString("N") : null),
            ("$state", incoming ? Delivery.Delivered : Delivery.Uncertain),
            ("$now", now), ("$context", contextId ?? (incoming ? Guid.NewGuid().ToString("N") : "")));
        insert.ExecuteNonQuery();
        using var select = Command(db, tx, $"SELECT {Fields} FROM mail WHERE incoming=$in AND message_id=$id",
            ("$in", incoming), ("$id", messageId));
        var saved = Rows(select).Single();
        if (saved.Body != body || contextId is not null && saved.ContextId != contextId)
            throw new ArgumentException("相同 messageId 的内容或上下文不同。");
        tx.Commit();
        return saved;
    }

    public BridgeMessage? IncomingTask(string id)
    {
        using var db = Open();
        using var cmd = Command(db, null, $"SELECT {Fields} FROM mail WHERE incoming=1 AND task_id=$id", ("$id", id));
        return Rows(cmd).SingleOrDefault();
    }

    public void SetDelivery(string messageId, string state, string? taskId = null, string? contextId = null)
    {
        using var db = Open();
        using var cmd = Command(db, null, """
            UPDATE mail SET state=$state, task_id=$task, context_id=COALESCE($context,context_id), updated=$now
            WHERE incoming=0 AND message_id=$id AND task_id IS NULL
            """, ("$state", state), ("$task", taskId), ("$context", contextId),
            ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$id", messageId));
        cmd.ExecuteNonQuery();
    }

    public BridgeMessage Reply(string taskId, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) throw new ArgumentException("回复不能为空。");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var update = Command(db, tx, """
            UPDATE mail SET reply=$body, state='replied', updated=$now
            WHERE incoming=1 AND task_id=$task AND reply IS NULL
            """, ("$body", body), ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$task", taskId));
        update.ExecuteNonQuery();
        using var select = Command(db, tx, $"SELECT {Fields} FROM mail WHERE incoming=1 AND task_id=$id", ("$id", taskId));
        var saved = Rows(select).SingleOrDefault() ?? throw new ArgumentException("未找到本端任务。");
        if (saved.Reply != body) throw new InvalidOperationException("此任务已有另一条回复。");
        tx.Commit();
        return saved;
    }

    public void SaveResult(string taskId, string body)
    {
        using var db = Open();
        using var cmd = Command(db, null, """
            UPDATE mail SET reply=$reply,state='replied',updated=$now
            WHERE incoming=0 AND task_id=$id AND reply IS NULL
            """, ("$reply", body), ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$id", taskId));
        cmd.ExecuteNonQuery();
    }

    public List<BridgeMessage> PendingOutgoing()
    {
        using var db = Open();
        using var cmd = Command(db, null, $"SELECT {Fields} FROM mail WHERE incoming=0 AND state='delivered' ORDER BY created");
        return Rows(cmd);
    }

    public Mailbox ReadInbox(string? peerNotice)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var select = Command(db, tx, $"SELECT {Fields} FROM mail WHERE (incoming=1 AND reply IS NULL) OR (incoming=0 AND state='replied' AND seen=0) ORDER BY created");
        var rows = Rows(select);
        using var mark = Command(db, tx, "UPDATE mail SET seen=1 WHERE incoming=0 AND state='replied' AND seen=0");
        mark.ExecuteNonQuery();
        tx.Commit();
        return new(rows.Where(m => m.Incoming).ToList(), rows.Where(m => !m.Incoming).ToList(), peerNotice);
    }

    public List<BridgeMessage> History()
    {
        using var db = Open();
        using var cmd = Command(db, null, $"SELECT {Fields} FROM mail ORDER BY created DESC, message_id DESC");
        return Rows(cmd);
    }

    internal (List<BridgeMessage> Rows, int Total) IncomingPage(
        string? contextId, bool? replied, DateTimeOffset? after, int offset, int size)
    {
        // Register and Reply store UTC round-trip timestamps. Compare in the same format and
        // keep the total and page on one snapshot, even when the offset is past the last row.
        const string filter = """
            FROM mail WHERE incoming=1
                AND ($context IS NULL OR context_id=$context)
                AND ($replied IS NULL OR (reply IS NOT NULL)=$replied)
                AND ($after IS NULL OR updated>$after)
            """;
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = Command(db, tx, $"SELECT COUNT(*) {filter}", ("$context", contextId),
            ("$replied", replied), ("$after", after?.ToUniversalTime().ToString("O")));
        int total = Convert.ToInt32(cmd.ExecuteScalar());
        cmd.CommandText = $"SELECT {Fields} {filter} ORDER BY updated DESC, task_id LIMIT $limit OFFSET $offset";
        cmd.Parameters.AddWithValue("$limit", size);
        cmd.Parameters.AddWithValue("$offset", offset);
        var rows = Rows(cmd);
        tx.Commit();
        return (rows, total);
    }
}
