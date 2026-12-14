using HarnessBridge;
using HarnessBridge.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if (args is ["--plan-preview"]) return await PlanFile.PreviewAsync();
if (args.Length>0 && args[0]=="--plan-file") return await PlanFile.RunAsync(args);
if (args.Length>0 && args[0]=="--plan-query") return PlanFile.Query(args);
if (args is ["--prepare-grok-desktop",var pendingGrok,"--origin",var pendingOrigin,"--data",var pendingRoot,"--agent",var pendingAgent])
{
    try {GrokDesktopIntake.Prepare(Path.GetFullPath(pendingRoot),pendingOrigin,pendingGrok,pendingAgent);Console.WriteLine("原票已登记，等待本工程的 Grok 桌面聊天回执。");return 0;}
    catch (Exception error) {Console.Error.WriteLine(error.Message);return 1;}
}
if (args is ["--install-grok-listener",var listenerFolder,"--data",var listenerRoot,"--agent",var listenerAgent])
{
    try {GrokHookInstall.Install(listenerFolder,listenerRoot,Environment.ProcessPath!,listenerAgent);return 0;}
    catch (Exception error) {Console.Error.WriteLine(error.Message);return 1;}
}
if (args is ["--grok-hook",var grokFolder,var grokRoot,var grokServer,var grokAgent,var duration])
{
    try
    {
        if (!int.TryParse(duration,out int seconds) || seconds is <0 or >3600) throw new ArgumentException("待机时间需在 0 至 3600 秒内。");
        using var input=await System.Text.Json.JsonDocument.ParseAsync(Console.OpenStandardInput());
        var followup=await GrokDesktopHook.HandleAsync(input.RootElement,grokFolder,grokRoot,grokServer,grokAgent,TimeSpan.FromSeconds(seconds),CancellationToken.None);
        var field=input.RootElement.TryGetProperty("hook_event_name",out var kind) && kind.GetString()=="sessionStart"?"additional_context":"followup_message";
        Console.WriteLine(followup is null?"{}":System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,string>{{field,followup}}));
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine("Bifrost Grok hook: "+error.Message);
        Console.WriteLine("{}");
        return 1;
    }
}
if (args is ["--recover-start-denial",var deniedDraft,"--data",var deniedData])
{
    try
    {
        var result=AntigravitySidecar.RecoverStartDenials(Path.GetFullPath(deniedData),deniedDraft,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Console.WriteLine($"新增 {result.Added} 条宿主权限拒绝回执。当前有 {result.Waiting} 张派工票的最近一次接单请求已被拒绝。");
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args is ["--recover-created-chat",var creationDraft,var receiptSidecar,"--data",var creationData])
{
    try
    {
        var result=AntigravitySidecar.RecoverCreatedChat(Path.GetFullPath(creationData),creationDraft,receiptSidecar,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Console.WriteLine($"已回填 {result.Bound} 个聊天编号，仍有 {result.Remaining} 个待确认。");
        return result.Remaining==0?0:1;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args is ["--allow-run-workspace",var writeRun,var writeFolder])
{
    var origin=new LaunchOptions("antigravity","default",null,null);
    await using var projects=new ProjectCoordinator(origin);
    try { new PlanDispatch(origin,projects).AllowWorkspace(writeRun,writeFolder); Console.WriteLine("已登记当前运行的单一工程目录。"); return 0; }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args is ["--recover-published",var priorProject,var priorWorkspace,var priorChat])
{
    try
    {
        var run=await AntigravityWorkspaceHook.RestorePublishedAsync(priorProject,priorWorkspace,priorChat,
            ProjectCoordinator.DataRoot(new LaunchOptions("antigravity","default",null,null)),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Console.WriteLine($"{run.DraftId} {run.RunProject} {run.State}");
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args is ["--recover-coordinator",var originalChat])
{
    try
    {
        int matched=AntigravityWorkspaceHook.Recover(originalChat,ProjectCoordinator.DataRoot(new LaunchOptions("antigravity","default",null,null)),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Console.WriteLine($"已核对原聊天中的 {matched} 次协调工具调用。");
        return matched>0?0:1;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args.Length>0 && args[0]=="--observe-antigravity")
{
    try
    {
        var observer=LaunchOptions.Parse(args[1..]);
        await AntigravityWorkspaceHook.ObserveAsync(Console.OpenStandardInput(),ProjectCoordinator.DataRoot(observer),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }
    catch (Exception e) { Console.Error.WriteLine("Harness Bridge workspace discovery: "+e.GetType().Name); }
    Console.WriteLine("{}");
    return 0;
}
if (args.Length > 0 && args[0]=="--install-dispatch")
{
    if (args.Length!=1 && !(args.Length==3 && args[1]=="--user-dir")) return 2;
    try
    {
        DispatchInstall.Run(args.Length==3 ? Path.GetFullPath(args[2]) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Console.WriteLine("已安装 Antigravity 本地插件 Bifrost (Harness Bridge)、派工 sidecar 和 Codex 协作技能。");
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
}
if (args.Length > 0 && args[0] == "--antigravity-sidecar")
{
    var serviceOptions = LaunchOptions.Parse(args[1..]);
    using var stopping = new CancellationTokenSource();
    Console.CancelKeyPress += (_,e) => { e.Cancel=true; stopping.Cancel(); };
    try { await AntigravitySidecar.RunAsync(ProjectCoordinator.DataRoot(serviceOptions),stopping.Token); }
    catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    return 0;
}
var options = LaunchOptions.Parse(args);
HarnessHost harness;
try { harness=HarnessHost.For(options); }
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message+" Usage: HarnessBridge.Mcp --side HOST [--data PATH]");
    return 2;
}
var host = Host.CreateApplicationBuilder();
host.Logging.ClearProviders();
host.Logging.AddConsole(log => log.LogToStandardErrorThreshold = LogLevel.Trace);
host.Services.AddSingleton(options);
host.Services.AddSingleton<LocalSession>();
host.Services.AddSingleton<ProjectCoordinator>();
host.Services.AddSingleton<PlanDispatch>();
var server=host.Services.AddMcpServer(o => o.ServerInstructions = harness.PlanCoordinator ?
    "When asked to build together, the first visible plan must name each participant's deliverables, boundaries, dependencies and acceptance. "+
    "Use the read-only plan_preview before displaying it, including in Plan mode. Pass those same tasks to plan_draft. "+
    "Codex, Antigravity and linked Pi sessions can coordinate. Pass the actual absolute project workspace to plan_targets and plan_draft. Pi defaults to Codex. "+
    "For Pi Coding Agent pass the initiating chat's exact open project folder to plan_targets and plan_draft. "+
    "Do not switch to a nested output directory, a scratch copy, another checkout or the adapter's directory. Show pi.workspace before approval. "+
    "For Pi-only dispatch, pi.model and pi.effort report session history. Never copy these into a draft. "+
    "If no project preference or user choice exists, open the Bifrost model picker for this workspace and wait for the user to save. "+
    "Refresh plan_targets, show pi.preferences before approval and omit model and reasoningEffort for project defaults. Verify the draft matches. "+
    "Use host=pi and include that target (agent and host=pi) in plan_draft. After confirmation, plan_execute wakes the bound Pi session through its extension. Watch work_next and plan_status. Do not ask for a chat ID, paste messages, run a second agent, or use a shell to delegate. "+
    "Ordinary requests need no conversation ID. Show whether the app will reuse a chat or create a dedicated one after approval. "+
    "Use plan_runs and plan_status.activity for questions, answers and versioned artifact paths. Respect waitingForDraft when a user pins a busy chat. "+
    "Keep the approved ownership. If the worker is blocked, arrange handoff of its own files or text and wait. "+
    "Only report collaboration acceptance after matching original owner submissions, shipped artifacts and independent tests. "+
    "Use harness_bridge MCP and its native transports for inter-agent communication and diagnosis. "+
    "For every Antigravity task, including writing and model trials, use this MCP server's plan_targets and plan_draft. After approval call the tool and arguments in afterConfirmation. The bridge sidecar owns the agentapi delivery to the desktop chat. "+
    "The route inherits the desktop chat's model and cannot verify its identity. Explain that when a specific model is requested. The standalone agy CLI and its model list are outside this route. "+
    "If an answered task stays queued, use plan_resume for its original agent and poll plan_status. Never use Computer Use, browser automation, or simulated input to operate the peer chat. Report host permission requests through the bridge. "+
    "After the user confirms (such as 执行), call plan_execute on the displayed revision and read progress.display and progress.chat. Track active work through work_next. "+
    "For Grok Build desktop, desktop_turn_required means the ticket is queued with no receiving desktop turn. Report the blocker in the initiating chat and retain the ticket. A prompt link or Create Chat dialog is pending host review. Leave desktop startup and confirmation to the host. Only the worker's work_next claim establishes receipt. "+
    "A Codex or Antigravity chat receiving a dispatch ticket calls work_start, work_next and work_finish. The coordinator waits on work_next and reports the actual returned result in its original chat. "+
    "Show progress.chat or work_next.chat in the originating chat on meaningful changes: task, owner, target chat, delivery vs claim, last observed action and time, blockers, artifact links and reported tests. Keep waiting through timeouts. "+
    "A failed test on a delivered task uses work_rework in the original project with its completionEvent. The original worker reads assignment.rework, writes a new version and supplies reworkEvent when finishing. "+
    "For an MCP-only participant use a target with agent and host, share runProject, and wait for project_join. "+
    "Owners attach evidence.files to project_send or work_finish. If finish permission is denied, report it using evidence.finishPermissionDenied, preserve the owner and wait for host authorization."
    : "Use work_listen with the actual workspace to await an approved assignment for this host. On timeout continue waiting while watching for work. A named project can also be joined with project_join. Use work_next to receive tasks, handle questions, and submit your own results with work_finish. "+
      "Attach artifact paths and SHA-256 in evidence.files. If the host denies work_finish, report evidence.finishPermissionDenied through project_send. Respect host permissions. Use project tools for communication.")
    .WithStdioServerTransport().WithTools<ProjectTools>();
if (harness.PairMailbox) server.WithTools<BridgeTools>();
if (harness.PlanCoordinator) server.WithTools<DispatchTools>();
using var stopPi = new CancellationTokenSource();
var inbox = options.Pi is {} link
    ? PiInbox.RunAsync(ProjectCoordinator.DataRoot(options),link,stopPi.Token) : Task.CompletedTask;
try { await host.Build().RunAsync(); }
finally { stopPi.Cancel(); await inbox; }
return 0;
