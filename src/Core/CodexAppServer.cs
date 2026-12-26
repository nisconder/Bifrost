using System.ComponentModel;
using System.Diagnostics;

namespace HarnessBridge;

// Each client owns its stdio transport. Only the client which starts a turn stays open for notifications.
internal sealed class CodexAppServer : IDisposable
{
    private readonly Process process;
    private long requestId;
    private JsonElement? completedTurn;
    private sealed record NativeAction(string Thread,string Turn,string Summary);
    private readonly Queue<NativeAction> earlyActions=new();
    private bool observingTurn;

    private CodexAppServer(Process child) => process = child;
    internal bool IsAlive => !process.HasExited;
    internal static bool TransportFailure(Exception e) => e is IOException or Win32Exception or OperationCanceledException
        or InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException;

    internal static string Executable()
    {
        string? configured = Environment.GetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured :
                throw new IOException("HARNESSBRIDGE_CODEX_CLI 需要指向已安装的 Codex 可执行文件。");
        string name = OperatingSystem.IsWindows() ? "codex.exe" : "codex";
        if (HarnessHost.FindOnPath(name) is {} installed) return installed;
        if (OperatingSystem.IsWindows())
        {
            foreach (string app in new[]{"ChatGPT","Codex"})
                foreach (var candidate in Process.GetProcessesByName(app))
                    using (candidate)
                        try
                        {
                            if (candidate.MainModule?.FileName is not { } file) continue;
                            string bundled = Path.Combine(Path.GetDirectoryName(file)!,"resources",name);
                            if (File.Exists(bundled)) return bundled;
                        }
                        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        }
        throw new IOException("找不到 Codex CLI。请安装 Codex 或在运行协作桥的环境中设置 HARNESSBRIDGE_CODEX_CLI。");
    }

    internal static async Task<CodexAppServer> OpenAsync(CancellationToken ct,string? workspace=null)
    {
        var start = Command("app-server","--stdio");
        if (workspace is not null) start.WorkingDirectory=workspace;
        var child = Process.Start(start) ?? throw new IOException("Codex App Server 启动失败。");
        child.BeginErrorReadLine(); // Drain the separate diagnostic stream; stdout is JSON-RPC only.
        var client = new CodexAppServer(child);
        try
        {
            await client.RequestAsync("initialize",new { clientInfo=new {name="harness_bridge",version="1.0"},capabilities=new {} },ct);
            await client.WriteAsync(new {method="initialized"},ct);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static ProcessStartInfo Command(params string[] arguments)
    {
        var start=new ProcessStartInfo(Executable()) { UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8 };
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        foreach (string key in start.Environment.Keys.Where(k=>k.StartsWith("ANTIGRAVITY_",StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment.Remove("CODEX_THREAD_ID");
        return start;
    }

    internal static async Task<string> QueueOnOwnerAsync(string chat,string folder,string prompt,CancellationToken ct)
    {
        using var child=Process.Start(Command("queue","--thread",chat,"--message",prompt,"--resume","--cd",folder))
            ?? throw new IOException("Codex 原会话队列启动失败。");
        child.StandardInput.Close();
        var output=child.StandardOutput.ReadToEndAsync(ct);
        var error=child.StandardError.ReadToEndAsync(ct);
        try
        {
            await child.WaitForExitAsync(ct);
            string diagnostic=(await output)+" "+(await error);
            if (child.ExitCode!=0) throw new IOException("Codex 原会话接收队列返回错误 "+child.ExitCode+"。");
            return diagnostic.Contains("resume",StringComparison.OrdinalIgnoreCase) &&
                diagnostic.Contains("warn",StringComparison.OrdinalIgnoreCase)
                ? "已进入原 Codex 聊天的原生队列，CLI 未确认唤起，等候原作者接单。"
                : "已进入原 Codex 聊天的原生队列，等候原作者接单。";
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    private async Task WriteAsync(object message,CancellationToken ct)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(),ct);
        await process.StandardInput.FlushAsync(ct);
    }

    private async Task<JsonElement> ReadAsync(CancellationToken ct)
    {
        string line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new EndOfStreamException("Codex App Server 已关闭连接。");
        return JsonElement.Parse(line);
    }

    internal async Task<JsonElement> RequestAsync(string method,object parameters,CancellationToken ct)
    {
        if (method=="turn/start") observingTurn=true;
        long id=++requestId;
        await WriteAsync(new {id,method,@params=parameters},ct);
        while (true)
        {
            var message=await ReadAsync(ct);
            if (message.TryGetProperty("method",out _))
            {
                if (observingTurn && ActionFrom(message) is {} action)
                {
                    if (earlyActions.Count==32) earlyActions.Dequeue();
                    earlyActions.Enqueue(action);
                }
                if (message.GetProperty("method").GetString()=="turn/completed") completedTurn=message;
                await HandleServerRequestAsync(message,ct);
                continue;
            }
            if (!message.TryGetProperty("id",out var response) || !response.TryGetInt64(out long received) || received!=id) continue;
            if (message.TryGetProperty("error",out var error))
                throw new IOException($"Codex {method}: {error.GetProperty("message").GetString()}");
            return message.GetProperty("result");
        }
    }

    private async Task HandleServerRequestAsync(JsonElement message,CancellationToken ct)
    {
        if (!message.TryGetProperty("id",out var id)) return;
        // Human approvals belong to the host. This transport has no authority to answer on the user's behalf.
        string method=message.GetProperty("method").GetString()!;
        if (method=="mcpServer/elicitation/request")
        {
            await WriteAsync(new {id,result=new {action="decline"}},ct);
            return; // A tool may be optional. Let the original worker handle the declined request.
        }
        await WriteAsync(new {id,error=new {code=-32601,message="Harness Bridge cannot provide interactive approval: "+method}},ct);
        // An unsupported client request fails that operation. Codex can still explain the blocker through the bridge.
    }

    private static NativeAction? ActionFrom(JsonElement message)
    {
        string? method=message.Text("method");
        if (method is not ("item/started" or "item/completed") || !message.TryGetProperty("params",out var p) ||
            !p.TryGetProperty("item",out var item) || p.Text("threadId") is not {} thread ||
            p.Text("turnId") is not {} turn) return null;
        bool started=method=="item/started";
        string? note=item.Text("type") switch
        {
            "commandExecution" when started=>"开始执行命令",
            "commandExecution" when item.TryGetProperty("exitCode",out var code) && code.ValueKind==JsonValueKind.Number &&
                code.TryGetInt32(out int value)=>"命令结束，退出码 "+value,
            "commandExecution"=>"命令结束",
            "fileChange" when started=>"开始修改工程文件",
            "fileChange"=>"文件变更操作结束",
            _=>null
        };
        return note is null?null:new(thread,turn,note);
    }

    internal async Task WaitTurnAsync(string thread,string turn,CancellationToken ct,Action<string>? observe=null)
    {
        void Report(NativeAction? a)
        {
            if (a is not null && a.Thread==thread && a.Turn==turn) observe?.Invoke(a.Summary);
        }
        while (earlyActions.TryDequeue(out var early)) Report(early);
        while (true)
        {
            var m=completedTurn ?? await ReadAsync(ct);
            completedTurn=null;
            if (!m.TryGetProperty("method",out var method)) continue;
            Report(ActionFrom(m));
            await HandleServerRequestAsync(m,ct);
            if (method.GetString()!="turn/completed" || !m.TryGetProperty("params",out var p) ||
                p.GetProperty("threadId").GetString()!=thread) continue;
            var result=p.GetProperty("turn");
            if (result.GetProperty("id").GetString()!=turn) continue;
            if (result.GetProperty("status").GetString()!="completed")
                throw new IOException("Codex 回合结束状态为 "+result.GetProperty("status").GetString()+"。请查看原聊天。");
            return;
        }
    }

    internal static bool SameFolder(string? actual,string expected) => actual is not null && Path.IsPathFullyQualified(actual) &&
        string.Equals(DispatchCatalog.Folder(actual),DispatchCatalog.Folder(expected),
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);

    private async Task ReadPagesAsync(string method, Func<string?,object> args, Action<JsonElement> add, CancellationToken ct)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        string? cursor=null;
        do
        {
            var page=await RequestAsync(method,args(cursor),ct);
            foreach (var row in page.GetProperty("data").EnumerateArray()) add(row);
            // Model catalogs tolerate unknown cursor shapes. Thread discovery requires a string.
            cursor = method=="model/list" ? page.Text("nextCursor") :
                page.TryGetProperty("nextCursor",out var next) ? next.GetString() : null;
            if (cursor is not null && !seen.Add(cursor))
                throw new IOException(method=="model/list" ? "Codex 模型清单返回了重复游标。" : "Codex 对话列表返回了重复游标。");
        } while (cursor is not null);
    }

    internal async Task<List<CodexModelChoice>> ModelsAsync(string? provider,bool includeHidden,CancellationToken ct)
    {
        var choices=new Dictionary<string,CodexModelChoice>(StringComparer.Ordinal);
        await ReadPagesAsync("model/list", cursor => new {modelProvider=provider,includeHidden,limit=100,cursor}, row =>
        {
            string? model=row.Text("model")??row.Text("id");
            if (string.IsNullOrEmpty(model)) return;
            var efforts=row.Child("supportedReasoningEfforts") is {ValueKind:JsonValueKind.Array} options
                ? options.EnumerateArray().Select(e=>e.Text("reasoningEffort")).OfType<string>().Distinct().ToArray() : [];
            choices.TryAdd(model,new(row.Text("id")??model,model,row.Text("displayName")??model,efforts,
                row.Child("isDefault").ValueKind==JsonValueKind.True));
        },ct);
        return choices.Values.ToList();
    }

    internal async Task<List<WorkspaceChat>> WorkspaceAsync(string workspace,CancellationToken ct)
    {
        string folder=DispatchCatalog.Folder(workspace);
        var found=new Dictionary<string,WorkspaceChat>(StringComparer.Ordinal);
        await ReadPagesAsync("thread/list", cursor => new {cwd=folder,archived=false,useStateDbOnly=true,modelProviders=Array.Empty<string>(),
            sourceKinds=new[]{"vscode","appServer"},limit=100,cursor}, t =>
        {
            if (!SameFolder(t.GetProperty("cwd").GetString(),folder) || t.Child("canAcceptDirectInput").ValueKind==JsonValueKind.False) return;
            if (!t.TryGetProperty("originator",out var origin) || origin.GetString() is not ("Codex Desktop" or "ChatGPT Desktop" or "harness_bridge")) return;
            string id=DispatchCatalog.Conversation(t.GetProperty("id").GetString()!);
            found[id]=new(id,DateTimeOffset.FromUnixTimeSeconds(t.GetProperty("updatedAt").GetInt64()),
                t.Text("name"),t.Text("model"),t.Text("reasoningEffort"));
        },ct);
        return found.Values.OrderByDescending(x=>x.LastSeen).ToList();
    }

    internal static async Task<List<WorkspaceChat>> DiscoverAsync(string workspace,CancellationToken cancellation,CodexClientStandby? standby=null)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        for (int attempt=0;;attempt++)
        {
            var client=standby is not null && attempt==0 ? await standby.RentAsync(null,timeout.Token) : await OpenAsync(timeout.Token);
            bool completed=false;
            try
            {
                var chats=await client.WorkspaceAsync(workspace,timeout.Token);
                completed=true;
                return chats;
            }
            // Retry a read-only listing once on a fresh transport. Never retry a write.
            catch (IOException e) when (standby is not null && attempt==0 && !timeout.IsCancellationRequested &&
                (e is EndOfStreamException || !client.IsAlive)) { }
            finally
            {
                if (completed && standby is not null) standby.ReturnDiscovery(client);
                else client.Dispose();
            }
        }
    }

    public void Dispose()
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        try { if (!process.WaitForExit(750)) process.Kill(entireProcessTree:true); }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
