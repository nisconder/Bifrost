using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using HarnessBridge.Desktop;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HarnessBridge.Checks;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["app-server","--stdio"] && Environment.GetEnvironmentVariable("HB_TEST_CODEX") is not null)
                return ReverseDispatchCheck.Serve();
            if (args is ["queue","--thread",var chat,"--message",var message,"--resume","--cd",var cwd] &&
                Environment.GetEnvironmentVariable("HB_TEST_CODEX") is {} fixture)
            {
                File.AppendAllText(Path.Combine(fixture,"owner-queue"),JsonSerializer.Serialize(new {chat,message,cwd})+Environment.NewLine);
                Console.WriteLine("warning: resume pending on desktop");
                return 0;
            }
            if (args.Length < 2) throw new ArgumentException("Checks reliability DATA | mcp/project/dispatch DATA MCP_EXE | launcher/ui DATA DESKTOP_EXE");
            string root = Path.Combine(Path.GetFullPath(args[1]), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            if (args[0]=="pi-terminal") return PiCheck.Terminal(root).GetAwaiter().GetResult();
            if (args[0]=="panel") return PanelCheck.VerifyAsync(root).GetAwaiter().GetResult();
            if (args[0]=="panel-scenarios") return PanelScenarioCheck.Run(root);
            if (args is ["panel-browse",_,var dataRoot,var selectedId]) return PanelCheck.Browse(root,dataRoot,selectedId);
            if (args is ["panel-view",_,var board,var workspace,var runId]) return PanelCheck.View(root,board,workspace,runId);
            if (args is ["queue-perf", _, var binary, var origin, var count])
                return QueuePerformanceCheck.RunAsync(root, Path.GetFullPath(binary), origin, int.Parse(count)).GetAwaiter().GetResult();
            if (args is ["idle-perf", _, var sidecar, var seconds])
                return IdlePerformanceCheck.RunAsync(root,Path.GetFullPath(sidecar),int.Parse(seconds)).GetAwaiter().GetResult();
            if (args is ["progress-page", _, var pageMcp, .. var rest])
                return ProgressPageCheck.RunAsync(root, Path.GetFullPath(pageMcp),
                    rest.Length >= 1 ? int.Parse(rest[0]) : 5,
                    rest.Length >= 2 ? Path.GetFullPath(rest[1]) : null).GetAwaiter().GetResult();
            int port = FindPorts();
            return args[0] switch
            {
                "reliability" => Reliability(root, port).GetAwaiter().GetResult(),
                "mcp" => McpRoundTrip(root, port, Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "project" => ProjectCheck.RunAsync(root,Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "dispatch" => DispatchCheck.RunAsync(root,Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "reverse" => ReverseDispatchCheck.RunAsync(root,Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "hosts" => HostCheck.Run(root,Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "pi" => PiCheck.Run(root,Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "launcher" => LauncherCheck.RunAsync(root, port, Path.GetFullPath(args[2])).GetAwaiter().GetResult(),
                "ui" => UiRun(root, port, Path.GetFullPath(args[2])),
                _ => throw new ArgumentException("未知检查")
            };
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static int FindPorts()
    {
        for (int i = 0; i < 100; i++)
        {
            int port = Random.Shared.Next(21000, 45000);
            using var first = new TcpListener(IPAddress.Loopback, port);
            using var next = new TcpListener(IPAddress.Loopback, port + 1);
            try { first.Start(); next.Start(); return port; } catch (SocketException) { }
        }
        throw new IOException("没有可用的连续测试端口。");
    }

    private static void Check(bool condition, string reason)
    { if (!condition) throw new InvalidOperationException(reason); }

    private sealed class LoseAck : DelegatingHandler
    {
        public bool Armed;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (!Armed) return response;
            Armed = false;
            response.Dispose();
            throw new HttpRequestException("Test: discard the peer's response after its durable commit.");
        }
    }

    private static async Task<int> Reliability(string root, int port)
    {
        var a = Pair.Create("codex", "test", true, root, port);
        var b = Pair.Create("antigravity", "test", true, root, port);
        var loss = new LoseAck();
        await using var first = await Endpoint.OpenAsync(a, loss);
        Endpoint? second = await Endpoint.OpenAsync(b);
        try
        {
            var sent = await Task.WhenAll(first.SendAsync("问题甲\n第二行"), second.SendAsync("问题乙\n第二行"), first.SendAsync("问题丙"));
            Check(sent.All(r => r.State == Delivery.Delivered), "同步双向回执 " + JsonSerializer.Serialize(sent));
            second.Reply(sent[2].TaskId!, "丙的答复");
            second.Reply(sent[0].TaskId!, "甲的答复");
            first.Reply(sent[1].TaskId!, "乙的答复");
            var firstInbox = await first.InboxAsync();
            var secondInbox = await second.InboxAsync();
            Check(firstInbox.Replies.Single(r => r.TaskId == sent[0].TaskId).Reply == "甲的答复" &&
                  firstInbox.Replies.Single(r => r.TaskId == sent[2].TaskId).Reply == "丙的答复" &&
                  secondInbox.Replies.Single().Reply == "乙的答复", "回复未按任务关联");
            Check((await first.InboxAsync()).Replies.Count == 0, "重复返回旧答复");
            var openCount = second.Store.History().Count(r => r.Incoming);

            loss.Armed = true;
            var uncertain = await first.SendAsync("已入库但回执丢失");
            Check(uncertain.State == Delivery.Uncertain, "回执丢失时应显示待确认");
            var committed = second.Store.History().Single(r => r.MessageId == uncertain.MessageId);
            await second.DisposeAsync(); second = null;
            var offline = await first.SendAsync("离线发送");
            Check(offline.State == Delivery.Offline, "关机后应提示离线：" + offline.Detail);
            second = await Endpoint.OpenAsync(b);
            var retried = await first.SendAsync("已入库但回执丢失", uncertain.MessageId);
            var online = await first.SendAsync("离线发送", offline.MessageId);
            Check(retried.TaskId == committed.TaskId && online.State == Delivery.Delivered, "重启重试回执错误");
            Check(second.Store.History().Count(r => r.Incoming) == openCount + 2, "重试后有重复记录");
            second.Reply(retried.TaskId!, "恢复成功");
            Check((await first.InboxAsync()).Replies.Single().Reply == "恢复成功", "恢复后查收失败");

            var duplicateId = Guid.NewGuid().ToString("N");
            var concurrent = await Task.WhenAll(first.SendAsync("同时重试", duplicateId), first.SendAsync("同时重试", duplicateId));
            Check(concurrent[0].TaskId is not null && concurrent[0].TaskId == concurrent[1].TaskId &&
                second.Store.History().Count(r => r.MessageId == duplicateId) == 1, "并发重试生成了重复任务");

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var denied = await http.PostAsync(new Uri(b.LocalUrl, "a2a"), new StringContent("{}"));
            Check(denied.StatusCode == HttpStatusCode.Unauthorized, "配对验证缺失");
            await second.DisposeAsync(); second = null;
            second = await Endpoint.OpenAsync(Pair.Create("antigravity", "different-pair", true, root, port));
            var wrong = await first.SendAsync("不得投递到另一对话");
            Check(wrong.State == Delivery.Rejected && second.Store.History().Count == 0, "错误配对接收了消息");
            Console.WriteLine("PASS simultaneous-bidirectional, reverse-replies, multiline, consumed-replies, peer-offline, durable-lost-ack, restart-dedup, concurrent-dedup, authentication, pair-isolation");
            return 0;
        }
        finally { if (second is not null) await second.DisposeAsync(); }
    }

    private static async Task<int> McpRoundTrip(string root, int port, string exe)
    {
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timer.Token;
        Task<McpClient> Launch(string side) => McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Name = side, Command = exe, Arguments = ["--side", side, "--data", root, "--base-port", port.ToString()]
        }), cancellationToken: ct);
        await using var a = await Launch("codex");
        await using var b = await Launch("antigravity");
        async Task<JsonElement> Call(McpClient client, string name, Dictionary<string,object?>? args = null)
        {
            var result = await client.CallToolAsync(name, args, cancellationToken: ct);
            var raw = string.Join("", result.Content.OfType<TextContentBlock>().Select(part => part.Text));
            Check(result.IsError != true, $"MCP {name} error: {raw}");
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        int toolCount=0;
        foreach (var client in new[] { a, b })
        {
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            var names = tools.Select(tool => tool.Name).ToHashSet();
            Check(names.SetEquals(["bridge_capabilities","work_listen","connect","inbox","reply","send","project_join","project_plan","project_context","project_send",
                "work_assign","work_rework","work_next","work_finish","work_block","work_answer","work_defer","plan_targets","plan_runs","plan_preview","plan_draft","plan_execute","plan_status","plan_resume","work_start","plan_retry"]), "MCP 工具清单错误");
            toolCount=names.Count;
            await Call(client, "connect", new() { ["session"] = "mcp-check" });
        }
        foreach (var (source, destination) in new[] { (a,b), (b,a) })
        {
            var marker = Guid.NewGuid().ToString("N");
            var sent = await Call(source, "send", new() { ["text"] = marker + "\n你好" });
            var inbox = await Call(destination, "inbox");
            var task = inbox.GetProperty("requests")[0];
            Check(task.GetProperty("body").GetString() == marker + "\n你好", "收件正文不同");
            var id = task.GetProperty("taskId").GetString();
            Check(id == sent.GetProperty("taskId").GetString(), "MCP 任务编号不同");
            await Call(destination, "reply", new() { ["taskId"] = id, ["text"] = "收到 " + marker });
            Check((await Call(source, "inbox")).GetProperty("replies")[0].GetProperty("reply").GetString() == "收到 " + marker, "MCP 回复不匹配");
        }
        Console.WriteLine($"PASS 2 independent MCP stdio processes, {toolCount} discovered tools, 2 mailbox round trips, unique markers");
        return 0;
    }

    private static int UiRun(string root, int port, string exe)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in new[] { "--side", "antigravity", "--session", "ui-bench", "--data", root, "--base-port", port.ToString() }) start.ArgumentList.Add(arg);
        var clock = Stopwatch.StartNew();
        using var peer = Process.Start(start) ?? throw new IOException("对端窗口启动失败");
        var pair = Pair.Create("codex", "ui-bench", true, root, port);
        var window = new MainWindow(pair);
        int exit = 1;
        window.Show();
        window.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(10));
                using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                while (true)
                {
                    try { using var response = await client.GetAsync(new Uri(pair.PeerUrl, ".well-known/agent-card.json"), limit.Token); if (response.IsSuccessStatusCode && peer.MainWindowHandle != IntPtr.Zero) break; }
                    catch (HttpRequestException) { }
                    peer.Refresh();
                    await Task.Delay(50, limit.Token);
                }
                var startup = clock.Elapsed.TotalMilliseconds;
                var samples = new List<double>();
                for (int i = 0; i < 330; i++)
                {
                    string prefix = $"{i:D4}";
                    window.Draft.Text = prefix + new string('测', 340);
                    var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    EventHandler? rendered = null;
                    rendered = (_, _) =>
                    {
                        if (window.StatusText.Text != "已送达" || window.Draft.Text.Length != 0) return;
                        CompositionTarget.Rendering -= rendered;
                        // Continue after WPF has processed the frame that contains the receipt.
                        window.Dispatcher.InvokeAsync(() => visible.TrySetResult(), DispatcherPriority.ContextIdle);
                    };
                    CompositionTarget.Rendering += rendered;
                    var sentAt = Stopwatch.GetTimestamp();
                    window.SendButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    try { await visible.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                    finally { CompositionTarget.Rendering -= rendered; }
                    if (i >= 30) samples.Add(Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
                }
                var rows = new MailStore(Pair.Create("antigravity", "ui-bench", true, root, port).DatabasePath).History();
                Check(rows.Count(r => r.Incoming) == 330 && rows.All(r => System.Text.Encoding.UTF8.GetByteCount(r.Body) == 1024), "验收消息数量或字节数错误");
                var sorted = samples.Order().ToArray();
                var p95 = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1];
                Console.WriteLine(JsonSerializer.Serialize(new { startup_ms = Math.Round(startup,2), samples = samples.Count, warmup = 30,
                    bytes = 1024, p50_ms = Math.Round(sorted[149],2), p95_ms = Math.Round(p95,2), max_ms = Math.Round(sorted[^1],2) }));
                exit = p95 <= 50 ? 0 : 2;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { window.Close(); app.Shutdown(); }
        });
        try { app.Run(); }
        finally
        {
            if (!peer.HasExited) { peer.CloseMainWindow(); if (!peer.WaitForExit(5000)) { peer.Kill(); peer.WaitForExit(); } }
        }
        return exit;
    }
}
