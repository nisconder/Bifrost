using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HarnessBridge;

public static class AntigravitySidecar
{
    internal sealed record DeliveryResult(string State,string? Detail=null,string? CreatedChat=null);

    internal static string? CreatedConversation(string receipt)
    {
        static string? Canonical(string? text) => Guid.TryParseExact(text,"D",out var id) && id!=Guid.Empty ? id.ToString("D") : null;
        try
        {
            using var document=JsonDocument.Parse(receipt);
            var root=document.RootElement;
            if (root.ValueKind==JsonValueKind.String) return Canonical(root.GetString());
            if (root.ValueKind==JsonValueKind.Object)
                foreach (string name in new[]{"conversationId","conversation_id","id"})
                    if (root.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String && Canonical(value.GetString()) is { } chat) return chat;
        }
        catch (JsonException) { }
        // Text-mode shims emit either the UUID or a one-line creation acknowledgement.
        var match=Regex.Match(receipt.Trim(),@"^(?:(?:created\s+(?:new\s+)?conversation|new\s+conversation|conversation(?:\s+id)?)[\s:=]+)?([0-9a-f-]{36})[.!]?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return match.Success?Canonical(match.Groups[1].Value):null;
    }

    internal static string Prompt(WakeJob job,string? publishedProject=null,bool legacy=false)
    {
        string safe = Guid.ParseExact(job.Ticket,"N").ToString("N");
        string run = publishedProject is null ? "HB-" + Guid.ParseExact(job.DraftId,"N").ToString("N") : Escape(publishedProject);
        // Encode all non-identifier characters as JSON UTF-16 escapes. Even the batch shim only sees shell-safe ASCII.
        static string Escape(string value) => string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'
            ? c.ToString() : "\\u"+((int)c).ToString("X4")));
        string alias=Escape(job.Agent);
        return (job.Continuation ? "Harness Bridge resume " : "Harness Bridge dispatch ") + safe + ". Use harness_bridge.work_start with ticket " + safe +
            ". If this chat has only the previous tool set use project_join with project " + run +
            " and agent " + alias + " decoded from JSON escapes. With the returned member call work_next in this chat until complete. Handle questions with work_answer." +
            " Do the assigned work and submit evidence with work_finish. If blocked ask via work_block and continue waiting." +
            (legacy?"":" Deliver engineering files by authorized project paths, checksums and compact test reports. A write denial is a task blocker.") +
            " Pass the returned cursor as after only once the batch is handled. On timeout continue waiting." +
            (job.Continuation ? " New bridge input is ready in this same approved run. Read assignment clarifications and dependency results. Use MCP for replies. Keep host permissions in effect." : "");
    }

    private static string? FindAgentApi()
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string absolute = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(absolute)) continue;
            foreach (string filename in OperatingSystem.IsWindows() ? new[]{"agentapi.exe","agentapi.bat","agentapi.cmd"} : new[]{"agentapi"})
            {
                string path = Path.Combine(absolute,filename);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    internal static Task<DeliveryResult> SendAsync(WakeJob job,CancellationToken stop) => SendNativeAsync(job.Chat,Prompt(job),stop);

    private static async Task<DeliveryResult> SendNativeAsync(string chat,string prompt,CancellationToken stop)
    {
        string? shim = FindAgentApi();
        if (shim is null) return new("queued","等待 Antigravity sidecar 提供 agentapi。");
        bool create=DispatchCatalog.IsDedicated(chat);
        var args=new List<string>{create?"new-conversation":"send-message"};
        args.Add(create?"--title="+DispatchCatalog.DedicatedTitle(chat):Guid.ParseExact(chat,"D").ToString("D"));
        var start = new ProcessStartInfo { FileName=shim,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true };
        if (Path.GetExtension(shim).Equals(".bat",StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(shim).Equals(".cmd",StringComparison.OrdinalIgnoreCase))
        {
            // The Google-supplied Windows shim is a batch file. The only variable message data
            // passed through cmd is canonical GUIDs and a shell-safe encoded alias.
            start.FileName = Path.Combine(Environment.SystemDirectory,"cmd.exe");
            start.Environment["HARNESSBRIDGE_AGENTAPI_SHIM"] = shim;
            // cmd treats '=' as a batch argument separator outside of quotes.
            start.Arguments = "/d /v:off /s /c \"\"%HARNESSBRIDGE_AGENTAPI_SHIM%\" "+args[0]+" \""+args[1]+"\" \""+prompt+"\"\"";
        }
        else
        {
            foreach (string arg in args) start.ArgumentList.Add(arg);
            start.ArgumentList.Add(prompt);
        }
        using var child = new Process { StartInfo=start };
        try { if (!child.Start()) return new("queued","agentapi 尚未启动。"); }
        catch (Win32Exception e) { return new("queued","无法启动 agentapi，系统错误 " + e.NativeErrorCode); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(limit.Token);
        Task<string> stderr = child.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await child.WaitForExitAsync(limit.Token);
            await Task.WhenAll(stdout,stderr);
            if (child.ExitCode == 0) return new("sent",CreatedChat:create?CreatedConversation(await stdout):null);
            string detail = (await stderr).Trim();
            if (detail.Length==0) detail=(await stdout).Trim();
            return new("uncertain",$"agentapi 退出码 {child.ExitCode}。{detail[..Math.Min(400,detail.Length)]}");
        }
        catch (OperationCanceledException)
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree:true); } catch (InvalidOperationException) { }
            return new("uncertain","agentapi 的回执未到，等待工作聊天凭票确认。");
        }
    }

    public static Task RunAsync(string root,CancellationToken stop) =>
        Task.WhenAll(RunForwardAsync(root,stop),CodexDispatch.RunAsync(root,stop,OperatingSystem.IsWindows()?OpenCodexDesktop:null),ReturnResultsAsync(root,stop),MonitorProgressAsync(root,stop));

    private static void OpenCodexDesktop(Uri url)
    {
        using var launch=Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
    }

    private static async Task MonitorProgressAsync(string root,CancellationToken stop)
    {
        var catalogs=new[]{new DispatchCatalog(root),new DispatchCatalog(root,origin:"antigravity")};
        while (!stop.IsCancellationRequested)
        {
            foreach (var catalog in catalogs)
                foreach (string id in catalog.PagesToUpdate())
                {
                    var p=catalog.Status(id);
                    try { catalog.SavePage(p); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("进度页更新失败 "+e.GetType().Name); }
                    if (catalog.Alert(p) is not {} alert) continue;
                    string prompt="Harness Bridge status update "+Guid.ParseExact(id,"N").ToString("N")+
                        ". Read plan_status for this draft in the original chat. Tell the user display.headline, display.problem, display.next and link display.page. Continue authorized work and wait for actual receipts.";
                    var sent=await SendNativeAsync(alert.Chat,prompt,stop);
                    if (sent.State=="queued") catalog.RearmAlert(id,alert.Key);
                }
            await Task.Delay(TimeSpan.FromSeconds(6),stop);
        }
    }

    private static async Task ReturnResultsAsync(string root,CancellationToken stop)
    {
        var catalog=new DispatchCatalog(root,origin:"antigravity");
        while (!stop.IsCancellationRequested)
        {
            if (catalog.ClaimWorkspaceNotice() is {} grant)
            {
                string grantPrompt="Harness Bridge workspace grant "+Guid.ParseExact(grant.Draft,"N").ToString("N")+
                    ". The operator approved workspace-write for the original project directory of this run. Answer the pending worker question with work_answer so the same Codex chat resumes. File handoffs use paths, checksums and test summaries. Check plan_status and await the actual workspace receipt and delivery.";
                var sent=await SendNativeAsync(grant.Chat,grantPrompt,stop);
                if (sent.State=="queued") catalog.RearmWorkspaceNotice(grant.Draft);
            }
            var notice=catalog.ClaimReturn();
            if (notice is null) { await Task.Delay(1200,stop); continue; }
            string id=Guid.ParseExact(notice.Draft,"N").ToString("N");
            string prompt="Harness Bridge coordinator update "+id+". Codex posted new work in this approved run. "+
                "Use plan_status with this draftId and work_next with your coordinator member in this original chat. "+
                "Answer pending questions and verify the returned work. Finish your assigned tasks and report actual results here.";
            var result=await SendNativeAsync(notice.Chat,prompt,stop);
            catalog.RecordReturn(notice,result.State);
        }
    }

    private static async Task RunForwardAsync(string root,CancellationToken stop)
    {
        var catalog = new DispatchCatalog(root);
        // Keep liveness fresh even when agentapi takes time to return for one conversation.
        async Task Heartbeat()
        {
            while (!stop.IsCancellationRequested) { catalog.Beat(); await Task.Delay(3000,stop); }
        }
        Task heart = Heartbeat();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                catalog.Reconcile();
                var job = catalog.Claim();
                if (job is null) { await Task.Delay(950,stop); continue; }
                var result = await SendAsync(job,stop);
                if (result.CreatedChat is { } chat) catalog.LearnCreated(job,chat);
                catalog.MarkSend(job,result.State,result.Detail);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { if (stop.IsCancellationRequested) { try { await heart; } catch (OperationCanceledException) { } } }
    }

    internal static string StartDesktop()
    {
        foreach (var proc in Process.GetProcessesByName("Antigravity"))
        {
            using (proc) if (!proc.HasExited) return "Antigravity 已运行，等待 sidecar 就绪。";
        }
        var paths = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","antigravity","Antigravity.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Antigravity","Antigravity.exe")
        };
        string? exe = paths.FirstOrDefault(File.Exists);
        if (exe is null) return "计划已入队。请启动已安装并配置好 sidecar 的 Antigravity。";
        try
        {
            using var launched = Process.Start(new ProcessStartInfo(exe) { UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden });
            return "已请求启动 Antigravity，等待 sidecar 就绪。";
        }
        catch (Win32Exception e) { return "计划已入队，启动 Antigravity 时发生系统错误 " + e.NativeErrorCode; }
    }
}
