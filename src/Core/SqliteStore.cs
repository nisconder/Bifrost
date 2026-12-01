using Microsoft.Data.Sqlite;

namespace HarnessBridge;

internal abstract class SqliteStore
{
    private readonly string connectionString;

    private readonly bool readOnly;
    protected SqliteStore(string directory, string filename,bool readOnly=false)
    {
        this.readOnly=readOnly;
        if (!readOnly) Directory.CreateDirectory(directory);
        connectionString = new SqliteConnectionStringBuilder
            { DataSource=Path.Combine(directory,filename), DefaultTimeout=5,
                Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate }.ToString();
    }

    protected SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        // Let SQLite acquire a briefly held WAL writer lock before the provider enters its longer retry interval.
        cmd.CommandText = "PRAGMA busy_timeout=150; " +
            (readOnly?"PRAGMA query_only=ON":"PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL");
        cmd.ExecuteNonQuery();
        return db;
    }

    protected T InTransaction<T>(Func<SqliteTransaction, T> action, bool readOnly = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: readOnly);
        T value = action(tx);
        tx.Commit();
        return value;
    }

    protected static SqliteCommand Query(SqliteTransaction tx, string sql, params object?[] args)
    {
        var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return cmd;
    }

    protected static int Execute(SqliteTransaction tx, string sql, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    protected static object? Scalar(SqliteTransaction tx, string sql, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        object? result = cmd.ExecuteScalar();
        return result is DBNull ? null : result;
    }

    protected static List<T> Select<T>(SqliteTransaction tx, string sql, Func<SqliteDataReader,T> read, params object?[] args)
    {
        using var cmd = Query(tx, sql, args);
        using var reader = cmd.ExecuteReader();
        var results = new List<T>();
        while (reader.Read()) results.Add(read(reader));
        return results;
    }
}
