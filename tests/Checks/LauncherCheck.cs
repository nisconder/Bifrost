using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace HarnessBridge.Checks;

internal static class LauncherCheck
{
    public static async Task<int> RunAsync(string root, int port, string exe)
    {
        var session = "launcher-" + Guid.NewGuid().ToString("N");
        var owned = new HashSet<int>();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };
        Process Launch()
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var arg in new[] { "--session", session, "--data", root, "--base-port", port.ToString() }) info.ArgumentList.Add(arg);
            return Process.Start(info) ?? throw new IOException("启动器未启动");
        }
        List<Process> Windows()
        {
            var result = new List<Process>();
            foreach (var p in Process.GetProcessesByName("HarnessBridge.Desktop"))
            {
                try
                {
                    if (p.MainWindowTitle.EndsWith(" · " + session, StringComparison.Ordinal) &&
                        string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                    { owned.Add(p.Id); result.Add(p); continue; }
                }
                catch (InvalidOperationException) { }
                p.Dispose();
            }
            return result;
        }
        async Task<List<Process>> WaitForPair()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var windows = Windows();
                if (windows.Count == 2)
                {
                    try
                    {
                        bool match = true;
                        foreach (var side in new[] { "codex", "antigravity" })
                        {
                            var pair = Pair.Create(side, session, true, root, port);
                            var card = await http.GetStringAsync(new Uri(pair.LocalUrl, ".well-known/agent-card.json"), deadline.Token);
                            using var doc = JsonDocument.Parse(card);
                            match &= doc.RootElement.GetProperty("name").GetString() == pair.CardName(side);
                        }
                        if (match) return windows;
                    }
                    catch (HttpRequestException) { }
                }
                foreach (var p in windows) p.Dispose();
                await Task.Delay(75, deadline.Token);
            }
        }
        try
        {
            var watch = Stopwatch.StartNew();
            using (var starter = Launch()) await starter.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            var windows = await WaitForPair();
            double ms = watch.Elapsed.TotalMilliseconds;
            var a = windows.Single(p => p.MainWindowTitle.Contains(" · Codex · "));
            var b = windows.Single(p => p.Id != a.Id);
            b.CloseMainWindow();
            await b.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            using (var again = Launch()) await again.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            var restarted = await WaitForPair();
            if (!restarted.Any(p => p.Id == a.Id) || restarted.Any(p => p.Id == b.Id)) throw new InvalidOperationException("重启了错误的窗口。");
            foreach (var p in restarted.Concat(windows)) p.Dispose();
            Console.WriteLine(JsonSerializer.Serialize(new { launcher_to_two_ready_ms = Math.Round(ms, 2), reopened_only_closed_side = true }));
            return 0;
        }
        finally
        {
            foreach (var p in Windows())
            {
                using (p)
                {
                    if (!owned.Contains(p.Id) || p.HasExited) continue;
                    p.CloseMainWindow();
                    if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(); }
                }
            }
        }
    }
}
