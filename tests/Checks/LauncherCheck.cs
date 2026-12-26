using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Text;

namespace HarnessBridge.Checks;

internal static class LauncherCheck
{
    // Process.MainWindowHandle may select an untitled WPF helper instead of the chat.
    private delegate bool WindowCallback(nint hwnd,nint state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(int thread,WindowCallback callback,nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint hwnd,StringBuilder title,int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int process);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(nint hwnd,uint msg,nint w,nint l);

    private sealed record ChatWindow(Process Owner,nint Handle,string Title)
    {
        internal int Id => Owner.Id;
        internal void Close()
        {
            const uint WM_CLOSE=0x0010;
            if (!Owner.HasExited && GetWindowThreadProcessId(Handle,out var pid)!=0 && pid==Id) PostMessage(Handle,WM_CLOSE,0,0);
        }
    }

    public static async Task<int> RunAsync(string root, int port, string exe)
    {
        var session = "launcher-" + Guid.NewGuid().ToString("N");
        // Keep the processes verified by both the executable path and this run's unique window title.
        // A window may disappear from the final enumeration before its process has released its DLLs.
        var owned = new Dictionary<int,ChatWindow>();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };
        Process Launch()
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var arg in new[] { "--session", session, "--data", root, "--base-port", port.ToString() }) info.ArgumentList.Add(arg);
            return Process.Start(info) ?? throw new IOException("启动器未启动");
        }
        List<ChatWindow> Windows()
        {
            var result = new List<ChatWindow>();
            foreach (var process in Process.GetProcessesByName("HarnessBridge.Desktop"))
            {
                try
                {
                    if (!string.Equals(process.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (ProcessThread thread in process.Threads)
                    {
                        using (thread) EnumThreadWindows(thread.Id,(hwnd,_) =>
                        {
                            if (!IsWindowVisible(hwnd)) return true;
                            var title = new StringBuilder(256);
                            GetWindowText(hwnd,title,title.Capacity);
                            if (!title.ToString().EndsWith(" · "+session,StringComparison.Ordinal)) return true;
                            if (!owned.TryGetValue(process.Id,out var chat))
                                owned.Add(process.Id,chat=new ChatWindow(process,hwnd,title.ToString()));
                            result.Add(chat);
                            return true;
                        },0);
                    }
                }
                catch (InvalidOperationException) { /* A duplicate launcher can exit during discovery. */ }
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
                finally
                {
                    if (owned.GetValueOrDefault(process.Id)?.Owner!=process) process.Dispose();
                }
            }
            return result;
        }
        async Task<List<ChatWindow>> WaitForPair()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string observed = "";
            while (true)
            {
                var windows = Windows();
                observed = $"windows={windows.Count} (PIDs {string.Join(",",windows.Select(w=>w.Id))})";
                if (windows.Count == 2)
                {
                    try
                    {
                        bool match = true;
                        foreach (var side in new[] { "codex", "antigravity" })
                        {
                            var pair = Pair.Create(side, session, true, root, port);
                            observed += $", checking {side} at port {pair.LocalUrl.Port}";
                            var card = await http.GetStringAsync(new Uri(pair.LocalUrl, ".well-known/agent-card.json"), deadline.Token);
                            using var doc = JsonDocument.Parse(card);
                            match &= doc.RootElement.GetProperty("name").GetString() == pair.CardName(side);
                        }
                        if (match) return windows;
                    }
                    catch (HttpRequestException error) { observed += " " + error.Message; }
                }
                try { await Task.Delay(75, deadline.Token); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    throw new TimeoutException("Launcher did not reach two matching windows and cards. "+observed);
                }
            }
        }
        try
        {
            var watch = Stopwatch.StartNew();
            using (var starter = Launch()) await starter.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            var windows = await WaitForPair();
            double ms = watch.Elapsed.TotalMilliseconds;
            var a = windows.Single(p => p.Title.Contains(" · Codex · "));
            var b = windows.Single(p => p.Id != a.Id);
            if (!b.Title.Contains(" · Antigravity · ")) throw new InvalidOperationException("未找到 Antigravity 窗口。");
            b.Close();
            await b.Owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            using (var again = Launch()) await again.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            var restarted = await WaitForPair();
            if (!restarted.Any(p => p.Id == a.Id) || restarted.Any(p => p.Id == b.Id) ||
                !restarted.Any(p => p.Title==b.Title)) throw new InvalidOperationException("重启了错误的窗口。");
            Console.WriteLine(JsonSerializer.Serialize(new { launcher_to_two_ready_ms = Math.Round(ms, 2), reopened_only_closed_side = true }));
            return 0;
        }
        finally
        {
            _ = Windows();
            foreach (var window in owned.Values)
            {
                using (var p=window.Owner)
                {
                    if (p.HasExited) continue;
                    window.Close();
                    if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(); }
                }
            }
        }
    }
}
