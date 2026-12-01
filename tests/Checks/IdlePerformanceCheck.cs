using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HarnessBridge.Checks;

internal static class IdlePerformanceCheck
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        internal ulong Reads, Writes, Other, BytesRead, BytesWritten, OtherBytes;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetProcessIoCounters(IntPtr process,out IoCounters counters);

    private static IoCounters Io(Process child) =>
        GetProcessIoCounters(child.Handle,out var io)?io:throw new System.ComponentModel.Win32Exception();

    private static SqliteConnection Observe(string root,string origin)
    {
        _=new DispatchCatalog(root,origin:origin);
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,DispatchCatalog.FileName(origin))}.ToString());
        db.Open();
        using var install=db.CreateCommand();
        install.CommandText="""
            CREATE TABLE perf_beats(n INTEGER NOT NULL);
            INSERT INTO perf_beats VALUES(0);
            CREATE TRIGGER perf_beat AFTER UPDATE OF beat ON sidecar BEGIN UPDATE perf_beats SET n=n+1; END;
            """;
        install.ExecuteNonQuery();
        return db;
    }

    private static long Beats(SqliteConnection db)
    {
        using var read=db.CreateCommand();
        read.CommandText="SELECT n FROM perf_beats";
        return Convert.ToInt64(read.ExecuteScalar());
    }

    internal static async Task<int> RunAsync(string root,string binary,int seconds)
    {
        if (seconds is <10 or >600) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var forward=Observe(root,"codex");
        using var reverse=Observe(root,"antigravity");
        var start=new ProcessStartInfo(binary){UseShellExecute=false,CreateNoWindow=true};
        foreach (string arg in new[]{"--antigravity-sidecar","--data",root}) start.ArgumentList.Add(arg);
        using var child=Process.Start(start)!;
        try
        {
            using var startup=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (Beats(forward)==0 || Beats(reverse)==0) await Task.Delay(200,startup.Token);
            long a=Beats(forward), b=Beats(reverse), tick=Stopwatch.GetTimestamp();
            var cpu=child.TotalProcessorTime;
            var before=Io(child);
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            child.Refresh();
            var after=Io(child);
            var elapsed=Stopwatch.GetElapsedTime(tick).TotalSeconds;
            var json=JsonSerializer.Serialize(new { binary, seconds=elapsed, cpuMs=(child.TotalProcessorTime-cpu).TotalMilliseconds,
                reads=after.Reads-before.Reads,writes=after.Writes-before.Writes,forwardBeats=Beats(forward)-a,
                reverseBeats=Beats(reverse)-b,activeProjects=0 });
            File.WriteAllText(Path.Combine(root,"idle.json"),json);
            Console.WriteLine(json);
            return 0;
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree:true);
            await child.WaitForExitAsync();
        }
    }
}
