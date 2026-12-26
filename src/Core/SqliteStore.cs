namespace HarnessBridge;

internal class SqliteStore(string path, bool readOnly = false, int timeout = 5, string pragmas = "PRAGMA synchronous=FULL")
{
    private readonly string connectionString = new SqliteConnectionStringBuilder {
        DataSource = path, DefaultTimeout = timeout,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
    }.ToString();
    internal const string Wal="PRAGMA journal_mode=WAL; ";
    protected static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // Let SQLite handle brief WAL writer contention before the provider's longer retry.
    protected SqliteStore(string directory,string filename,bool readOnly=false,string? schema=null,Action<SqliteTransaction>? migrate=null)
        : this(Path.Combine(directory, filename), readOnly, 5, "PRAGMA busy_timeout=150; " +
            (readOnly ? "PRAGMA query_only=ON" : "PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL"))
    {
        if (readOnly) return;
        Directory.CreateDirectory(directory);
        if (schema is not null) Initialize(schema,migrate);
    }

    internal SqliteStore Initialize(string schema, Action<SqliteTransaction>? migrate = null)
    {
        Run<int>(migrate is null ? null : tx => { migrate(tx); return 0; }, false, schema);
        return this;
    }

    internal T Read<T>(Func<SqliteTransaction,T> query) => Run(query, true);
    internal T Write<T>(Func<SqliteTransaction,T> change) => Run(change, false);
    protected void Write(Action<SqliteTransaction> change) => Write(tx=>{ change(tx); return 0; });

    protected List<T> ReadRows<T>(string sql, Func<SqliteDataReader,T> read, params object?[] args) =>
        Read(tx => Select(tx,sql,read,args));
    protected string? ReadText(string sql, params object?[] args) => Read(tx => (string?)Scalar(tx,sql,args));
    protected bool ReadExists(string sql, params object?[] args) => Read(tx => HasRow(tx,sql,args));
    protected int Write(string sql, params object?[] args) => Write(tx => Execute(tx,sql,args));

    // Schema creation and WAL selection must finish before the migration's write transaction.
    private T Run<T>(Func<SqliteTransaction,T>? action, bool deferred, string? schema = null)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        ReadOnlySpan<string> setup=schema is null ? [pragmas] : [pragmas,schema];
        foreach (string sql in setup)
        {
            // Fast path for connection settings only. Let the provider retry locks and run each schema batch once.
            if (sql==pragmas && SQLitePCL.raw.sqlite3_exec(db.Handle,sql)==0) continue;
            using var cmd=db.CreateCommand();
            cmd.CommandText=sql;
            cmd.ExecuteNonQuery();
        }
        if (action is null) return default!;
        using var tx = db.BeginTransaction(deferred);
        T result = action(tx);
        tx.Commit();
        return result;
    }

    internal static bool HasSchema(SqliteTransaction tx, string name) =>
        HasRow(tx, "SELECT 1 FROM sqlite_master WHERE name=$p0", name);

    protected static bool HasColumn(SqliteTransaction tx, string table, string column) =>
        HasRow(tx, "SELECT 1 FROM pragma_table_info($p0) WHERE name=$p1", table, column);

    // Schema identifiers and types are fixed by the stores. A batch may share a single schema read.
    protected static bool AddMissingColumn(SqliteTransaction tx,string table,string name,string type,List<string>? existing=null)
    {
        if (existing?.Contains(name) ?? HasColumn(tx,table,name)) return false;
        Execute(tx,$"ALTER TABLE {table} ADD COLUMN {name} {type}");
        return true;
    }

    protected static DateTimeOffset Timestamp(SqliteDataReader row,int index) =>
        DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(index));

    internal static string? Optional(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    // Batch writes rebind one command in caller order, including the order observed by triggers.
    protected static T Query<T>(SqliteTransaction tx,string sql,Func<SqliteCommand,T> run,params IEnumerable<object?[]> rows)
    {
        using var cmd=tx.Connection!.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText=sql;
        T result=default!;
        bool timed=sql.Contains("$now");
        foreach (var values in rows)
        {
            cmd.Parameters.Clear();
            for (int i=0;i<values.Length;i++) cmd.Parameters.AddWithValue("$p"+i,values[i] ?? DBNull.Value);
            // $now is sampled once per execution, after any wait for the write lock.
            if (timed) cmd.Parameters.AddWithValue("$now",Now);
            result=run(cmd);
        }
        return result;
    }

    protected static void ExecuteRows(SqliteTransaction tx,string sql,IEnumerable<object?[]> rows) =>
        Query(tx,sql,cmd=>cmd.ExecuteNonQuery(),rows);

    internal static int Execute(SqliteTransaction tx, string sql, params object?[] args) =>
        Query(tx,sql,cmd=>cmd.ExecuteNonQuery(),args);

    internal static object? Scalar(SqliteTransaction tx, string sql, params object?[] args) =>
        Query(tx,sql,cmd=>cmd.ExecuteScalar(),args) is { } value and not DBNull ? value : null;

    internal static bool HasRow(SqliteTransaction tx, string sql, params object?[] args) =>
        Scalar(tx, sql, args) is not null;

    internal static List<T> Select<T>(SqliteTransaction tx, string sql, Func<SqliteDataReader,T> read, params object?[] args) =>
        SelectRows(tx,sql,read,[args]);

    protected static List<T> SelectRows<T>(SqliteTransaction tx,string sql,Func<SqliteDataReader,T> read,IEnumerable<object?[]> rows)
    {
        var results = new List<T>();
        Query(tx,sql,cmd =>
        {
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) results.Add(read(reader));
            return results.Count;
        },rows);
        return results;
    }
}
