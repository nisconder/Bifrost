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
                if (chat=="queue-diagnostics")
                {
                    if (message=="hold")
                    {
                        File.WriteAllText(Path.Combine(fixture,"holding.tmp"),Environment.ProcessId.ToString());
                        File.Move(Path.Combine(fixture,"holding.tmp"),Path.Combine(fixture,"holding.pid"));
                        Thread.Sleep(15_000);
                        return 9;
                    }
                    Console.Out.Write(new string('x',256*1024)+"WARN");
                    Console.Error.Write(new string('y',256*1024)+(message=="split"?"RESUME":"ok"));
                    return message=="fail"?17:0;
                }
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
                "ui-messages" => UiMessages(root,port),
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

    private static async Task CheckTaskPages(string root)
    {
        var path = Path.Combine(root, "pages.sqlite");
        var store = new MailStore(path);
        var mailbox = new ProtocolMailbox(store, _ => { });
        var open = store.Register(true, "a", "question", "topic");
        var done = store.Register(true, "b", "request", "topic");
        store.Register(false, "c", "outgoing", "topic");
        var other = store.Register(true, "d", "other", "other");
        store.Reply(done.TaskId!, "answer");
        // Exercise timestamp ties and a one-tick boundary without relying on the system clock.
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            db.Open();
            using var setup = db.CreateCommand();
            setup.CommandText = """
                UPDATE mail SET updated = CASE WHEN message_id='b' THEN '2026-01-01T00:00:00.0000001+00:00'
                    ELSE '2026-01-01T00:00:00.0000000+00:00' END
                """;
            setup.ExecuteNonQuery();
        }

        var first = await mailbox.ListTasksAsync(new() { ContextId = "topic", PageSize = 1, HistoryLength = 0 }, null);
        Check(first.TotalSize == 2 && first.NextPageToken == "1" && first.Tasks.Single().Id == done.TaskId
            && first.Tasks[0].History is null && first.Tasks[0].Artifacts is null, "首屏任务范围或内容错误");
        var next = await mailbox.ListTasksAsync(new() { ContextId = "topic", PageToken = first.NextPageToken }, null);
        Check(next.TotalSize == 2 && next.NextPageToken == "" && next.Tasks.Single().Id == open.TaskId
            && next.Tasks[0].History!.Single().Parts.Single().Text == "question", "第二屏任务错误");
        var completed = await mailbox.ListTasksAsync(new() { Status = A2A.TaskState.Completed, IncludeArtifacts = true }, null);
        Check(completed.TotalSize == 1 && completed.Tasks.Single().Artifacts!.Single().Parts.Single().Text == "answer",
            "已回复任务筛选错误");
        var after = await mailbox.ListTasksAsync(new() { StatusTimestampAfter = first.Tasks[0].Status.Timestamp }, null);
        Check(after.TotalSize == 0, "更新时间下界应为开区间");
        var recent = await mailbox.ListTasksAsync(new() { StatusTimestampAfter =
            new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.FromHours(8)) }, null);
        Check(recent.TotalSize == 1 && recent.Tasks.Single().Id == done.TaskId, "时间筛选的偏移或精度错误");
        var pending = await mailbox.ListTasksAsync(new() { Status = A2A.TaskState.Submitted }, null);
        Check(pending.Tasks.Select(t => t.Id).SequenceEqual(new[] { open.TaskId, other.TaskId }.Order()),
            "相同更新时间的任务顺序错误");
        var empty = await mailbox.ListTasksAsync(new() { PageToken = "2147483647" }, null);
        Check(empty.TotalSize == 3 && empty.Tasks.Count == 0 && empty.NextPageToken == "", "超出分页范围时丢失总数");
        var absent = await mailbox.ListTasksAsync(new() { Status = A2A.TaskState.Working }, null);
        Check(absent.TotalSize == 0, "未匹配状态不应返回任务");
        var received = await mailbox.GetTaskAsync(new() { Id = done.TaskId! }, null);
        Check(received.History is [{ MessageId:"b",Role:A2A.Role.User,ContextId:"topic" } m] && m.TaskId==done.TaskId
            && received.Artifacts is [{Name:"reply"} reply] && reply.ArtifactId==done.TaskId+"-reply"
            && received.Status.State==A2A.TaskState.Completed && received.Status.Timestamp==first.Tasks[0].Status.Timestamp,
            "direct task read lost identity, timestamp or reply");
        static async Task Expect(A2A.A2AErrorCode code, Func<Task> request)
        {
            try { await request(); throw new Exception("accepted invalid request "+code); }
            catch(A2A.A2AException e) when(e.ErrorCode==code) { }
        }
        await Expect(A2A.A2AErrorCode.TaskNotFound,()=>mailbox.GetTaskAsync(new() { Id = "none" },null));
        await Expect(A2A.A2AErrorCode.TaskNotFound,()=>mailbox.CancelTaskAsync(new() { Id = "none" },null));
        await Expect(A2A.A2AErrorCode.TaskNotCancelable,()=>mailbox.CancelTaskAsync(new() { Id = open.TaskId! },null));
        foreach (var invalid in new A2A.ListTasksRequest[] { new() {PageToken="-1"},new() {PageToken="x"},
            new() {HistoryLength=-1},new() {PageSize=101},new() {PageSize=0,Status=A2A.TaskState.Working} })
            await Expect(A2A.A2AErrorCode.InvalidParams,()=>mailbox.ListTasksAsync(invalid,null));

        var command=new A2A.SendMessageRequest { Message=new A2A.Message { Role=A2A.Role.User, MessageId="hold", ContextId="pending",
            Parts=[A2A.Part.FromText("abc"),A2A.Part.FromText("中文")] }};
        using var stop = new CancellationTokenSource();
        var waiting = mailbox.SendMessageAsync(command,null,stop.Token);
        Check(!waiting.IsCompleted, "request omitted the wait for a reply");
        stop.Cancel();
        try { await waiting; throw new Exception("wait ignored cancellation"); }
        catch(OperationCanceledException) { }
        var saved=store.History().Single(m=>m.MessageId=="hold");
        store.Reply(saved.TaskId!,"ack");
        var replay=await mailbox.SendMessageAsync(command,null);
        Check(replay.Task?.Id==saved.TaskId && saved.Body=="abc中文"
            && replay.Task!.Artifacts!.Single().Parts.Single().Text=="ack","cancelled wait lost or duplicated committed request");
    }

    private static void CheckMailReplay(string root)
    {
        string path = Path.Combine(root, "replay.sqlite");
        var store = new MailStore(path);
        var request = store.Register(true, "shared", "in", "topic");
        store.Register(false, "shared", "out");
        store.SetDelivery("shared", Delivery.Delivered, "peer-task", "peer-topic");
        store.SetDelivery("shared", Delivery.Offline);
        Check(store.PendingOutgoing().Single() is { TaskId: "peer-task", ContextId: "peer-topic" },
            "a stale failure overwrote a committed peer receipt");
        var answer = store.Reply(request.TaskId!, "answer");
        Check(store.Reply(request.TaskId!, "answer") == answer, "reply replay changed its timestamp");
        try { store.Reply(request.TaskId!, "different"); throw new Exception("accepted a second reply"); }
        catch (InvalidOperationException) { }
        try { store.Register(true, "shared", "in", "another"); throw new Exception("accepted a different context"); }
        catch (ArgumentException) { }
        store.SaveResult("peer-task", "first");
        store.SaveResult("peer-task", "obsolete");
        var reopened = new MailStore(path);
        var inbox = reopened.ReadInbox("offline");
        Check(inbox.PeerNotice == "offline" && inbox.Requests.Count == 0 && inbox.Replies.Single().Reply == "first",
            "reopen lost the first peer reply or mixed directions");
        Check(store.ReadInbox(null).Replies.Count == 0 && reopened.IncomingTask(request.TaskId!) == answer
            && reopened.History().Count == 2, "read marks or duplicate rejection failed to persist");
    }

    private static void CheckIdentifiers(string root,int port)
    {
        static string Digest(string text)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(text)));
        const string composed="工程-é",decomposed="工程-e\u0301";
        string scope=Digest(composed)[..32];
        var pair=Pair.Create("codex"," "+decomposed+" ",true,root,port);
        Check(pair.Session==composed && Path.GetFileName(pair.DirectoryPath)==scope &&
            ProjectCoordinator.ProjectScope(decomposed)==scope, "normalized project or pair identity changed");

        string folder=Path.Combine(root,"Docs"),agent="测试";
        string Key(string path)=>OperatingSystem.IsWindows()?path.ToUpperInvariant():path;
        string source=Key(folder)+"\0"+agent;
        var choice=(TargetChoice)PlanDispatch.ReadWorkspace(root,"targets",folder,agent);
        Check(choice.CreatedTitle=="Harness-Bridge-"+Digest(source)[..12],"dedicated chat title changed");
        Check(PiSessions.DedicatedId(root,folder+Path.DirectorySeparatorChar,agent)==
            "bifrost-"+Digest(Key(root)+"\0"+source)[..24].ToLowerInvariant(),"Pi session identity changed");

        const string ticket="fa50196e646149d480b434e0a87c0419";
        var job=new WakeJob(ticket,"",agent,"");
        Check(CodexDispatch.MessageId(job)==Guid.Parse(ticket) && CodexDispatch.MessageId(job with {Signal=42})==
            new Guid(Convert.FromHexString(Digest(ticket+"/42")[..32])),"Codex message identity changed");
    }

    private static async Task ClosingProbes(Pair pair)
    {
        // Hold the first discovery open with a silent local peer. Other probes wait for the same discovery.
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var listener=new TcpListener(IPAddress.Loopback,pair.PeerUrl.Port);
        listener.Start();
        var endpoint=await Endpoint.OpenAsync(pair,limit.Token);
        async Task Probe()
        {
            try { await endpoint.ProbeAsync(); }
            catch (ObjectDisposedException) { } // HTTP clients may already be closed when the next probe starts.
        }
        var probes=Enumerable.Range(0,6).Select(_=>Probe()).ToArray();
        using var remote=await listener.AcceptTcpClientAsync(limit.Token);
        await endpoint.DisposeAsync();
        await Task.WhenAll(probes).WaitAsync(limit.Token);
    }

    private static async Task<int> Reliability(string root, int port)
    {
        CheckIdentifiers(root,port);
        CheckMailReplay(root);
        await CheckTaskPages(root);
        var a = Pair.Create("codex", "test", true, root, port);
        var b = Pair.Create("antigravity", "test", true, root, port);
        var keys=await Task.WhenAll(Enumerable.Range(0,24).Select(i=>Task.Run((i%2==0?a:b).GetKey)));
        Check(keys.Distinct().Count()==1 && keys[0].Length==64 && keys[0].All(Uri.IsHexDigit) &&
            !Directory.EnumerateFiles(a.DirectoryPath,"*.tmp").Any(),"并发创建配对密钥出现竞争或临时文件残留");
        var damaged=Pair.Create("codex","损坏",true,root,port);
        var keyFile=Path.Combine(damaged.DirectoryPath,"pair.key");
        File.WriteAllText(keyFile,"invalid");
        try { damaged.GetKey(); throw new Exception("无效密钥被静默替换"); }
        catch (InvalidDataException) { Check(File.ReadAllText(keyFile)=="invalid","损坏的密钥文件被改写"); }
        await ClosingProbes(a);
        var loss = new LoseAck();
        await using var first = await Endpoint.OpenAsync(a, loss);
        Check((await first.InboxAsync()).PeerNotice is null, "空收件箱不应连接离线的对端");
        try
        {
            await using var duplicate=await Endpoint.OpenAsync(a);
            throw new InvalidOperationException("同一端口重复启动成功");
        }
        catch (IOException) { }
        await using (var coordinator=new ProjectCoordinator(new("codex","default",root,null)))
        {
            using var stop=new CancellationTokenSource();
            stop.Cancel();
            try { await coordinator.JoinAsync("恢复","甲",stop.Token); throw new InvalidOperationException("启动忽略取消"); }
            catch (OperationCanceledException) { }
            var joins=await Task.WhenAll(Enumerable.Range(0,8).Select(i=>coordinator.JoinAsync("恢复","成员"+i,CancellationToken.None)));
            var board=await coordinator.ContextAsync(joins[0].Member,CancellationToken.None);
            Check(board.Members.Count==8,"取消后重启、并发加入丢失成员");
        }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { await first.ProbeAsync(cancelled.Token); throw new Exception("取消探测被当作离线"); }
            catch (OperationCanceledException) { }
        }
        Check(await first.ProbeAsync() is not null, "未启动的对端被报告为在线");
        Endpoint? second = await Endpoint.OpenAsync(b);
        try
        {
            var sent = await Task.WhenAll(first.SendAsync("问题甲\n第二行"), second.SendAsync("问题乙\n第二行"), first.SendAsync("问题丙"));
            Check(sent.All(r => r.State == Delivery.Delivered), "同步双向回执 " + JsonSerializer.Serialize(sent));
            second.Reply(sent[2].TaskId!, "丙的答复");
            second.Reply(sent[0].TaskId!, "甲的答复");
            first.Reply(sent[1].TaskId!, "乙的答复");
            loss.Armed = true;
            var missed = await first.InboxAsync();
            Check(missed.PeerNotice == Delivery.Label(Delivery.Uncertain) && missed.Replies.Count == 0,
                "查收失败后应保留待查回执");
            Check(await first.ProbeAsync() is null, "丢失查收响应后未能重新连接");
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
            Check(denied.Headers.WwwAuthenticate.Single().Scheme == "Bearer", "收件端应声明 Bearer 认证");
            using var card = JsonDocument.Parse(await http.GetStringAsync(new Uri(b.LocalUrl, ".well-known/agent-card.json")));
            Check(!card.RootElement.GetRawText().Contains(b.GetKey(),StringComparison.OrdinalIgnoreCase),"公开卡片泄露配对密钥");
            Check(card.RootElement.GetProperty("version").GetString() == "1.0.0"
                && card.RootElement.GetProperty("skills")[0].GetProperty("id").GetString() == "mail",
                "公开的收件端能力或版本改变");
            await second.DisposeAsync(); second = null;
            second = await Endpoint.OpenAsync(Pair.Create("antigravity", "different-pair", true, root, port));
            var wrong = await first.SendAsync("不得投递到另一对话");
            Check(wrong.State == Delivery.Rejected && second.Store.History().Count == 0, "错误配对接收了消息");
            Check(await first.ProbeAsync() == "对端端口上的 Agent Card 与当前配对不符。", "探测未校验新对端身份");
            Console.WriteLine("PASS cold-probe, cancelled-probe, interrupted-inbox, task-pagination, simultaneous-bidirectional, reverse-replies, multiline, consumed-replies, peer-offline, durable-lost-ack, restart-dedup, concurrent-dedup, authentication, pair-isolation");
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

    private static int UiMessages(string root,int port)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var window=new MainWindow(Pair.Create("codex","ui-messages",true,root,port));
        int exit=1;
        window.Show();
        window.Dispatcher.InvokeAsync(async () =>
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(35));
            async Task Until(Func<bool> predicate)
            {
                while(!predicate()) await Task.Delay(10,limit.Token);
            }
            void Click(Button button)
            {
                Check(button.IsVisible && button.IsEnabled,"unavailable action: "+button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            try
            {
                await window.Ready.WaitAsync(limit.Token);
                window.Draft.Text="offline";
                Click(window.SendButton);
                await Until(()=>window.RetryButton.IsVisible && window.RetryButton.IsEnabled);
                var failed=(BridgeMessage)window.Messages.SelectedItem;
                Check(!failed.Incoming && failed.TaskId is null && window.Draft.Text=="","missing failed send");
                await using var peer=await Endpoint.OpenAsync(Pair.Create("antigravity","ui-messages",true,root,port),limit.Token);
                window.Draft.Text="draft";
                Click(window.RetryButton);
                await Until(()=>window.StatusText.Text=="已送达" && window.InboxButton.IsEnabled);
                var delivered=peer.Store.History().Single();
                Check(delivered.MessageId==failed.MessageId && window.Draft.Text=="draft","retry changed id or reset draft");
                peer.Reply(delivered.TaskId!,"ack");
                var sent=await peer.SendAsync("question",ct:limit.Token);
                Click(window.InboxButton);
                await Until(()=>window.ReplyButton.IsVisible && window.ReplyButton.IsEnabled);
                Check(window.DetailBody.Text=="question" && window.Messages.Items.Count==2,"wrong inbox selection");
                Click(window.ReplyButton);
                Click(window.CancelReplyButton);
                Check(window.Draft.Text=="draft" && !window.CancelReplyButton.IsVisible,"cancel lost the draft");
                Click(window.ReplyButton);
                window.Draft.Text="answer";
                Click(window.SendButton);
                await Until(()=>window.StatusText.Text=="已回复" && window.InboxButton.IsEnabled);
                var reply=(await peer.InboxAsync(limit.Token)).Replies.Single();
                Check(reply.TaskId==sent.TaskId && reply.Reply=="answer" && window.Draft.Text=="","reply not delivered");
                window.Messages.SelectedItem=window.Messages.Items.Cast<BridgeMessage>().Single(m=>!m.Incoming);
                Check(window.DetailBody.Text=="offline\n\n回复\nack" && !window.RetryButton.IsVisible,"wrong outgoing detail");
                window.Draft.Text="unsent";
                Click(window.InboxButton);
                await Until(()=>window.InboxButton.IsEnabled);
                Check(window.Messages.SelectedItem is BridgeMessage selected && !selected.Incoming && selected.MessageId==failed.MessageId &&
                    window.DetailBody.Text=="offline\n\n回复\nack" && window.Messages.Items.Count==2 && window.Draft.Text=="unsent",
                    "refresh without pending mail lost the current selection or unsent draft");
                Console.WriteLine("PASS offline retry, inbox, reply, cancel, refresh, selection and draft retention.");
                exit=0;
            }
            catch(Exception ex) { Console.Error.WriteLine(ex); }
            finally { window.Close(); app.Shutdown(); }
        });
        app.Run();
        return exit;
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
