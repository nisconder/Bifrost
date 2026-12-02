using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HarnessBridge;

public static class AntigravitySidecar
{
    internal const string ProgramName = "agentapi";
    internal static string OperationFor(bool create) => create ? "new-conversation" : "send-message";
    private static readonly string[] ProgramFiles = OperatingSystem.IsWindows()
        ? [ProgramName+".exe",ProgramName+".bat",ProgramName+".cmd"] : [ProgramName];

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

    private static bool ValidServerName(string name) => name.Length is >=1 and <=64 && char.IsAsciiLetter(name[0]) &&
        name.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static string ConfiguredServerName => Environment.GetEnvironmentVariable("HARNESSBRIDGE_MCP_SERVER") ?? "harness_bridge";

    internal static bool MatchesPrompt(WakeJob job,string prompt)
    {
        // The host's workspace hook can run in a different process from the named sidecar.
        // Match the complete generated message against the already-issued ticket and its actual assignee.
        const string start=". Use ",end=".work_start with ticket ";
        int index=prompt.IndexOf(start,StringComparison.Ordinal), finish=prompt.IndexOf(end,StringComparison.Ordinal);
        if (index<0 || finish<index+start.Length || finish-index-start.Length>64) return false;
        string name=prompt[(index+start.Length)..finish];
        return ValidServerName(name) && (prompt==Prompt(job,serverName:name) || prompt==Prompt(job,legacy:true,serverName:name));
    }

    internal static string Prompt(WakeJob job,string? publishedProject=null,bool legacy=false,string? serverName=null)
    {
        string server=serverName ?? ConfiguredServerName;
        if (!ValidServerName(server))
            throw new ArgumentException("HARNESSBRIDGE_MCP_SERVER 需要使用宿主登记的服务器名（字母开头，最长 64 个字母、数字、下划线或连字符）。");
        string safe = Guid.ParseExact(job.Ticket,"N").ToString("N");
        string run = publishedProject is null ? "HB-" + Guid.ParseExact(job.DraftId,"N").ToString("N") : Escape(publishedProject);
        // Encode all non-identifier characters as JSON UTF-16 escapes. Even the batch shim only sees shell-safe ASCII.
        static string Escape(string value) => string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'
            ? c.ToString() : "\\u"+((int)c).ToString("X4")));
        string alias=Escape(job.Agent);
        string join=server=="harness_bridge" ? ". If this chat has only the previous tool set use project_join with project " :
            ". Use this same named MCP server for every bridge call. If the server is missing or rejects the ticket, report that result. Only if it is available with the previous tool set use "+server+".project_join with project ";
        return (job.Continuation ? "Harness Bridge resume " : "Harness Bridge dispatch ") + safe + ". Use "+server+".work_start with ticket " + safe +
            join + run +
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
            foreach (string filename in ProgramFiles)
            {
                string path = Path.Combine(absolute,filename);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    internal static Task<DeliveryResult> SendAsync(WakeJob job,CancellationToken stop) => SendNativeAsync(job.Chat,Prompt(job),stop);

    internal static string? CreationProjectIssue(string? expected,string? data,string profile)
    {
        if (expected is null) return null;
        if (!Guid.TryParseExact(expected,"D",out var project) || project==Guid.Empty)
            return "派工所指定的 Antigravity 工程 ID 无效。";
        string? runtime=AntigravityCreationReceipts.RuntimeDirectory(data);
        if (runtime is null) return "尚未取得 Antigravity sidecar 运行目录，无法核对创建聊天所用的工程。";
        string root=Path.Combine(profile,".gemini","antigravity","sidecar_data");
        string service=Path.GetRelativePath(root,runtime).Replace(Path.DirectorySeparatorChar,'/');
        if (service is "." or ".." || service.StartsWith("../",StringComparison.Ordinal) || Path.IsPathRooted(service))
            return "当前 sidecar 的运行目录无法对应到宿主登记的服务。";
        try
        {
            using var stream=new FileStream(Path.Combine(profile,".gemini","config","config.json"),FileMode.Open,
                FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var doc=JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind!=JsonValueKind.Object || !doc.RootElement.TryGetProperty("sidecars",out var services) ||
                services.ValueKind!=JsonValueKind.Object || !services.TryGetProperty(service,out var item) ||
                item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty("enabled",out var enabled) ||
                enabled.ValueKind!=JsonValueKind.True || !item.TryGetProperty("projectId",out var field) ||
                field.ValueKind!=JsonValueKind.String || !Guid.TryParseExact(field.GetString(),"D",out var registered))
                return $"Antigravity 尚未为服务 {service} 登记可核对的目标工程，等待创建。";
            return registered==project ? null : $"Antigravity 当前登记的创建工程为 {registered:D}，此派工指定 {project:D}。请核对该 sidecar 的 projectId。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { return "暂时无法读取 Antigravity 的 sidecar 工程登记，等待核对。"; }
    }

    private static async Task<DeliveryResult> SendNativeAsync(string chat,string prompt,CancellationToken stop)
    {
        bool create=DispatchCatalog.IsDedicated(chat);
        if (create && CreationProjectIssue(Environment.GetEnvironmentVariable("HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID"),
            Environment.GetEnvironmentVariable("ANTIGRAVITY_EXECUTABLE_DATA_DIR"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is {} issue)
            return new("settings_blocked",issue);
        string? shim = FindAgentApi();
        if (shim is null) return new("queued","等待 Antigravity sidecar 提供 agentapi。");
        var args=new List<string>{OperationFor(create)};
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
        Task.WhenAll(RunForwardAsync(root,stop),CodexDispatch.RunAsync(root,stop,OperatingSystem.IsWindows()?OpenCodexDesktop:null),
            ReturnResultsAsync(root,stop),MonitorProgressAsync(root,stop,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    public static (int Bound, int Remaining) RecoverCreatedChat(string root,string draftId,string sidecarId,string profile)
    {
        if (sidecarId.Length is <1 or >128 || !sidecarId.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("需要 Antigravity 登记的 sidecar 名称。");
        var read = new DispatchCatalog(root,readOnly:true);
        string id = read.ReadDraft(draftId).DraftId;
        var jobs = read.UnboundCreations(id);
        var catalog = new DispatchCatalog(root);
        int bound = 0;
        if (jobs.Count > 0)
        {
            string events = Path.Combine(profile,".gemini","antigravity","sidecar_data",sidecarId,"events");
            if (!Directory.Exists(events)) throw new DirectoryNotFoundException("找不到该 sidecar 的原生事件目录。");
            bound = new AntigravityCreationReceipts(events).Recover(catalog,jobs,ConfiguredServerName);
        }
        // This maintenance path never starts a sidecar, wakes a chat or acknowledges an assignment.
        // A retry also repairs a missing progress file if the previous process exited after binding the ID.
        catalog.SavePage(catalog.Status(id,readOnly:true));
        return (bound,catalog.UnboundCreations(id).Count);
    }

    public static (int Added,int Waiting) RecoverStartDenials(string root,string draftId,string profile)
    {
        string id=new DispatchCatalog(root,readOnly:true).ReadDraft(draftId).DraftId;
        var catalog=new DispatchCatalog(root);
        var receipts=new AntigravityStartReceipts(profile,ConfiguredServerName);
        int added=receipts.Recover(catalog,id);
        var progress=catalog.Status(id,readOnly:true);
        catalog.SavePage(progress);
        return (added,progress.Deliveries.Count(d=>d.StartDenied is not null));
    }

    private static void OpenCodexDesktop(Uri url)
    {
        using var launch=Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
    }

    internal static async Task MonitorProgressAsync(string root,CancellationToken stop,string profile)
    {
        using var changed=new DispatchSignal(root,DispatchChannel.Progress);
        var catalogs=new[]{new DispatchCatalog(root),new DispatchCatalog(root,origin:"antigravity")};
        var creations=AntigravityCreationReceipts.FromSidecar(Environment.GetEnvironmentVariable("ANTIGRAVITY_EXECUTABLE_DATA_DIR"));
        var starts=new AntigravityStartReceipts(profile,ConfiguredServerName);
        var retryAfter=new Dictionary<string,long>();
        Task<string?>? sending=null;
        async Task<string?> SendAlert(DispatchCatalog catalog,string id,(string Chat,string Key) alert)
        {
            string prompt="Harness Bridge status update "+Guid.ParseExact(id,"N").ToString("N")+
                ". Read plan_status for this draft in the original chat. Tell the user display.headline, display.problem, display.next and link display.page. Continue authorized work and wait for actual receipts.";
            var sent=await SendNativeAsync(alert.Chat,prompt,stop);
            if (sent.State=="queued") catalog.RearmAlert(id,alert.Key);
            changed.Set();
            return sent.State=="queued"?id:null;
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { creations?.Poll(catalogs[0]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine("暂时无法读取 Antigravity 创建回执 "+e.GetType().Name); }
                if (sending is {IsCompleted:true})
                {
                    if (await sending is {} retry) retryAfter[retry]=Environment.TickCount64+6000;
                    sending=null;
                }
                foreach (string retry in retryAfter.Keys.Where(k=>retryAfter[k]<=Environment.TickCount64).ToArray())
                    retryAfter.Remove(retry);
                foreach (var catalog in catalogs)
                {
                    var pages=catalog.PagesToUpdate();
                    if (catalog.Origin=="codex" && pages.Count>0) starts.Poll(catalog);
                    foreach (string id in pages)
                    {
                        var p=catalog.Status(id);
                        try { catalog.SavePage(p); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("进度页更新失败 "+e.GetType().Name); }
                        if (sending is null && !retryAfter.ContainsKey(id) && catalog.Alert(p) is {} alert)
                            sending=SendAlert(catalog,id,alert);
                    }
                }
                await changed.WaitAsync(TimeSpan.FromSeconds(6),stop);
            }
        }
        finally { if (sending is not null) await sending; }
    }

    private static async Task ReturnResultsAsync(string root,CancellationToken stop)
    {
        using var changed=new DispatchSignal(root,DispatchChannel.Returns);
        var catalog=new DispatchCatalog(root,origin:"antigravity");
        var active=new Dictionary<string,Task>(StringComparer.Ordinal);
        long nextGrant=0;
        async Task SendGrant(string draft,string chat)
        {
            try
            {
                string grantPrompt="Harness Bridge workspace grant "+Guid.ParseExact(draft,"N").ToString("N")+
                    ". The operator approved workspace-write for the original project directory of this run. Answer the pending worker question with work_answer so the same Codex chat resumes. File handoffs use paths, checksums and test summaries. Check plan_status and await the actual workspace receipt and delivery.";
                if ((await SendNativeAsync(chat,grantPrompt,stop)).State=="queued") catalog.RearmWorkspaceNotice(draft);
            }
            finally { changed.Set(); }
        }
        async Task SendReturn(CoordinatorNotice notice)
        {
            try
            {
                string id=Guid.ParseExact(notice.Draft,"N").ToString("N");
                string prompt="Harness Bridge coordinator update "+id+". Codex posted new work in this approved run. "+
                    "Use plan_status with this draftId and work_next with your coordinator member in this original chat. "+
                    "Answer pending questions and verify the returned work. Finish your assigned tasks and report actual results here.";
                var result=await SendNativeAsync(notice.Chat,prompt,stop);
                catalog.RecordReturn(notice,result.State);
            }
            finally { changed.Set(); }
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (string chat in active.Keys.Where(k=>active[k].IsCompleted).ToArray())
                {
                    await active[chat];
                    active.Remove(chat);
                }
                if (active.Count<DispatchPump.Capacity && Environment.TickCount64>=nextGrant && catalog.ClaimWorkspaceNotice() is {} grant)
                {
                    nextGrant=Environment.TickCount64+2000;
                    if (active.ContainsKey(grant.Chat)) catalog.RearmWorkspaceNotice(grant.Draft);
                    else active.Add(grant.Chat,SendGrant(grant.Draft,grant.Chat));
                }
                while (active.Count<DispatchPump.Capacity && catalog.ClaimReturn(active.Keys) is {} notice)
                    active.Add(notice.Chat,SendReturn(notice));
                await changed.WaitAsync(TimeSpan.FromSeconds(2),stop);
            }
        }
        finally { await Task.WhenAll(active.Values); }
    }

    private static Task RunForwardAsync(string root,CancellationToken stop) =>
        DispatchPump.RunAsync(root,"codex",async (catalog,job,ct)=>
        {
            var result=await SendAsync(job,ct);
            if (result.CreatedChat is {} chat) catalog.LearnCreated(job,chat);
            catalog.MarkSend(job,result.State,result.Detail);
        },stop);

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
