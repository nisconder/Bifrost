using Microsoft.Data.Sqlite;

namespace HarnessBridge;

internal class SqliteStore
{
    private readonly string connectionString;
    private readonly string setup;
    protected static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal SqliteStore(string path, bool readOnly = false, int timeout = 5, string pragmas = "PRAGMA synchronous=FULL")
    {
        connectionString = new SqliteConnectionStringBuilder {
            DataSource = path, DefaultTimeout = timeout,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
        }.ToString();
        setup = pragmas;
    }

    // Let SQLite handle brief WAL writer contention before the provider's longer retry.
    protected SqliteStore(string directory, string filename, bool readOnly = false)
        : this(Path.Combine(directory, filename), readOnly, 5, "PRAGMA busy_timeout=150; " +
            (readOnly ? "PRAGMA query_only=ON" : "PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL"))
    {
        if (!readOnly) Directory.CreateDirectory(directory);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = setup;
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal void Initialize(string schema, Action<SqliteTransaction>? migrate = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; " + schema;
        cmd.ExecuteNonQuery();
        if (migrate is null) return;
        using var tx = db.BeginTransaction();
        migrate(tx);
        tx.Commit();
    }

    protected static bool HasSchema(SqliteTransaction tx, string name) =>
        Scalar(tx, "SELECT 1 FROM sqlite_master WHERE name=$p0", name) is not null;

    protected static bool HasColumn(SqliteTransaction tx, string table, string column) =>
        Scalar(tx, "SELECT 1 FROM pragma_table_info($p0) WHERE name=$p1", table, column) is not null;

    internal static string? Optional(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    internal T InTransaction<T>(Func<SqliteTransaction, T> action, bool readOnly = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: readOnly);
        T value = action(tx);
        tx.Commit();
        return value;
    }

    private static SqliteCommand Query(SqliteTransaction tx, string sql, params object?[] args)
    {
        var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return cmd;
    }

    internal static int Execute(SqliteTransaction tx, string sql, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteTransaction tx, string sql, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        object? result = cmd.ExecuteScalar();
        return result is DBNull ? null : result;
    }

    internal static List<T> Select<T>(SqliteTransaction tx, string sql, Func<SqliteDataReader,T> read, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        using var reader = cmd.ExecuteReader();
        var results = new List<T>();
        while (reader.Read()) results.Add(read(reader));
        return results;
    }
}
