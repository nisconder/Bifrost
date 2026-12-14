namespace HarnessBridge;

public sealed record QueuedPlan(string Coordinator,PlanProgress Progress,string? Desktop);
public sealed record WorkOffer(string State,string? DraftId=null,ProjectMember? Participant=null);

public sealed class PlanDispatch(LaunchOptions options,ProjectCoordinator projects)
{
    public const string DraftTool = "plan_draft";
    public const string ExecuteTool = "plan_execute";
    private readonly DispatchCatalog catalog = new(ProjectCoordinator.DataRoot(options),origin:options.Side is "antigravity" or "pi"?"antigravity":"codex");

    private void RequirePlanner()
    {
        if (!HarnessHost.For(options).PlanCoordinator) throw new InvalidOperationException("此宿主未提供原生派工入口。");
        if (options.Pi is {} pi && !PiSessions.Owns(ProjectCoordinator.DataRoot(options),pi))
            throw new InvalidOperationException("当前 Pi 会话还没有连接此任务板。");
    }

    // The two native queues are indexed by destination. Pi's actual identity stays in the approved plan.
    private DispatchCatalog ForPeer(string? peer) => options.Pi is not null && peer=="antigravity"
        ? new DispatchCatalog(ProjectCoordinator.DataRoot(options)) : catalog;

    private DispatchCatalog ForPlan(string draftId) => ForPlan(draftId,out _);

    private DispatchCatalog ForPlan(string draftId,out PlanProposal plan)
    {
        var source=catalog;
        if (options.Pi is not null && !catalog.ContainsPlan(draftId)) source=ForPeer("antigravity");
        plan=source.ReadDraft(draftId);
        if (plan.Content.CoordinatorHost!=options.Side ||
            (options.Pi is {} pi && !DispatchCatalog.MatchesPi(plan,plan.Content.Coordinator,pi)))
            throw new InvalidOperationException("请在原发起会话处理此计划。");
        return source;
    }

    // Validate the issuing chat's current roots again before an existing Pi plan can launch.
    public string? PiWorkspaceFor(string draftId)
    {
        RequirePlanner();
        ForPlan(draftId,out var draft);
        return draft.Content.Targets.Any(t=>t.Host=="pi") ? draft.Content.Workspace : null;
    }

    private void CheckFolder(string workspace)
    {
        if (options.Pi is {} pi && !CodexAppServer.SameFolder(DispatchCatalog.Folder(workspace),pi.Workspace))
            throw new ArgumentException("该目录与本 Pi 会话的工作区不一致。");
    }

    // Operator entry point. A grant is for one already approved run and its original workspace.
    public void AllowWorkspace(string id,string workspace)
    {
        RequireHost("antigravity");
        var run=catalog.ReadDraft(id);
        if (run.State!="running" || !Directory.Exists(workspace) || !CodexAppServer.SameFolder(run.Content.Workspace,workspace))
            throw new ArgumentException("仅可授权正在运行的原计划所绑定的确切工程目录。");
        catalog.AllowWorkspace(id,DispatchCatalog.Folder(workspace));
        DispatchSignal.BoardChanged(ProjectCoordinator.DataRoot(options));
    }

    private void RequireHost(string host)
    {
        if (options.Side != host) throw new InvalidOperationException("应在 " + host + " 的原聊天中调用此工具。");
    }

    public PlanProposal Draft(string project,string plan,string context,WorkItem[] tasks,ChatTarget[]? targets,
        string coordinator,string? draftId,int? baseRevision,string? workspace=null,DivisionPreview? division=null,string? workspaceAccess=null,string? reasoningEffort=null,string? model=null)
    {
        RequirePlanner();
        workspace??=options.Pi?.Workspace;
        if (workspace is not null) CheckFolder(workspace);
        if (draftId is null && options.Side!="pi" && coordinator!="pi" && tasks.Any(t=>t.Assignee=="pi") &&
            targets?.Any(t=>t.Agent=="pi")!=true)
            targets=[..targets??[],new ChatTarget("pi",Host:"pi")];
        var queue=draftId is null ? ForPeer(targets?.FirstOrDefault(t=>t.Host=="antigravity")?.Host) : ForPlan(draftId);
        List<WorkspaceChat>? live=null;
        if (queue.Peer=="codex" && tasks.Any(t=>t.Assignee!=coordinator && targets?.Any(x=>x.Agent==t.Assignee && x.Host!="codex")!=true))
        {
            workspace ??= draftId is null?null:queue.ReadDraft(draftId).Content.Workspace;
            if (workspace is null || !Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace))
                throw new ArgumentException("派给 Codex 需要已选定且存在的工程绝对目录 workspace。");
            live=CodexAppServer.DiscoverAsync(workspace,CancellationToken.None,projects.CodexDiscovery).GetAwaiter().GetResult();
        }
        return queue.SaveDraft(project,coordinator,plan,context,tasks,targets,draftId,baseRevision,workspace,division,live,workspaceAccess:workspaceAccess,reasoningEffort:reasoningEffort,model:model,pi:options.Pi);
    }

    public TargetChoice Targets(string workspace,string agent,string? host=null)
    {
        RequirePlanner();
        CheckFolder(workspace);
        host ??= agent=="pi" && options.Side!="pi" ? "pi":catalog.Peer;
        if (host==options.Side) throw new ArgumentException("请选择对端宿主。");
        if (!HarnessHost.Describe(host).NativeChatWake) return JoinedTarget(ProjectCoordinator.DataRoot(options),workspace,agent,host);
        var live=host=="codex"?CodexAppServer.DiscoverAsync(workspace,CancellationToken.None,projects.CodexDiscovery).GetAwaiter().GetResult():null;
        return ForPeer(host).Choices(workspace,agent,live);
    }

    public List<WorkspaceRun> Runs(string workspace)
    {
        RequirePlanner();
        CheckFolder(workspace);
        if (options.Pi is not {} pi) return catalog.Runs(workspace);
        return catalog.Runs(workspace,pi.Chat).Concat(ForPeer("antigravity").Runs(workspace,pi.Chat))
            .OrderByDescending(r=>r.Created).Take(20).ToList();
    }

    public async Task<WorkOffer> ListenAsync(string workspace,string? agent,int waitSeconds,CancellationToken ct)
    {
        string folder=DispatchCatalog.Folder(workspace);
        if (agent is not null) agent=ProjectStore.Name(agent);
        if (waitSeconds is <0 or >45) throw new ArgumentException("单次等候时间为 0 至 45 秒。");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var catalogs=new List<DispatchCatalog>{catalog};
            if (File.Exists(Path.Combine(ProjectCoordinator.DataRoot(options),DispatchCatalog.FileName(catalog.Peer))))
                catalogs.Add(new DispatchCatalog(ProjectCoordinator.DataRoot(options),true,catalog.Peer));
            var open=catalogs.SelectMany(c=>c.Offers(folder,options.Side!,agent)
                .Where(o=>options.Side!="pi" || DispatchCatalog.MatchesPi(c.ReadDraft(o.Draft),o.Agent,options.Pi))
                .Where(o=>!c.WorkspaceBoardFinished(o.Draft)).Select(o=>(o.Draft,o.Agent,Catalog:c))).ToArray();
            if (agent is null && open.Select(o=>o.Agent).Distinct().Skip(1).Any())
                throw new ArgumentException("本目录有多个适合本宿主的角色，请提供 agent："+string.Join("、",open.Select(o=>o.Agent).Distinct()));
            if (open.Length>0)
            {
                var first=open[0];
                var participant=await projects.JoinAsync(first.Catalog.ReadDraft(first.Draft).RunProject,first.Agent,ct);
                new DispatchCatalog(ProjectCoordinator.DataRoot(options),origin:first.Catalog.Origin).JoinedOffer(first.Draft,first.Agent);
                return new("joined",first.Draft,participant);
            }
            var remaining=TimeSpan.FromSeconds(waitSeconds)-elapsed.Elapsed;
            if (remaining<=TimeSpan.Zero) return new("timeout");
            await Task.Delay(remaining<TimeSpan.FromMilliseconds(750)?remaining:TimeSpan.FromMilliseconds(750),ct);
        }
    }

    private static TargetChoice JoinedTarget(string root,string workspace,string agent,string host)
    {
        string folder=DispatchCatalog.Folder(workspace);
        agent=ProjectStore.Name(agent);
        if (host=="pi") return PiSessions.Target(root,folder,agent);
        var choice=new TargetChoice(new ChatTarget(agent,Host:host),"mcp_project_join",[]);
        if(host!="grok-build")return choice;
        string? chat=GrokDesktopHook.Active(root,folder).GetValueOrDefault(agent);
        return choice with {GrokDesktop=new(chat is null?"desktop_turn_required":"desktop_standby",chat)};
    }

    public static object ReadWorkspace(string dataRoot,string action,string workspace,string agent,string? host=null,string origin="codex")
    {
        string dbPath=Path.Combine(dataRoot,DispatchCatalog.FileName(origin));
        string peer=origin=="codex"?"antigravity":"codex";
        host ??= agent=="pi"?"pi":peer;
        if (action=="status")
        {
            if (!File.Exists(dbPath)) throw new ArgumentException("找不到该发起方的计划数据库。");
            return new DispatchCatalog(dataRoot,true,origin).Status(workspace,readOnly:true);
        }
        string folder=DispatchCatalog.Folder(workspace);
        agent=ProjectStore.Name(agent);
        if (action=="targets" && !HarnessHost.Describe(host).NativeChatWake) return JoinedTarget(dataRoot,folder,agent,host);
        if (action=="targets" && host!=peer) throw new ArgumentException("请选择对端宿主。");
        DispatchCatalog? read=File.Exists(dbPath)?new(dataRoot,true,origin):null;
        bool indexed=read?.HasWorkspaceIndex()==true;
        var live=action=="targets" && host=="codex"?CodexAppServer.DiscoverAsync(folder,CancellationToken.None).GetAwaiter().GetResult():null;
        return action switch
        {
            "targets" => indexed?read!.Choices(folder,agent,live):live?.Count==1?
                new TargetChoice(new(agent,live[0].ConversationId,Host:host),"only_workspace_chat",live):
                DispatchCatalog.NewTarget(folder,agent,live??[],host),
            "runs" => indexed?read!.Runs(folder):new List<WorkspaceRun>(),
            _ => throw new ArgumentException("只读工程查询支持 targets 和 runs。")
        };
    }

    public QueuedPlan Confirm(string draftId,int revision,string? reasoningEffort=null)
    {
        RequirePlanner();
        var queue=ForPlan(draftId);
        if (reasoningEffort is not null && DispatchCatalog.NormalizeEffort(reasoningEffort)!=queue.ReadDraft(draftId).Content.ReasoningEffort)
            throw new ArgumentException("请先在草案中修改思考深度，再确认对应版本。");
        var approved = queue.Approve(draftId,revision);
        queue.PublishApproved(approved);
        var progress = queue.Status(approved.DraftId);
        try { queue.SavePage(progress); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("本次进度页暂时无法写入 "+e.GetType().Name); }
        return new(approved.Content.Coordinator,progress,EnsureQueuedDesktop(queue,progress));
    }

    public async Task<QueuedPlan> ConfirmPublishedAsync(string project,string workspace,CancellationToken ct,string? reasoningEffort=null)
    {
        RequireHost("antigravity");
        project=ProjectStore.Name(project);
        if (!Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace))
            throw new ArgumentException("请提供已发布工程的实际绝对目录 workspace。");
        if (project.StartsWith("HB-",StringComparison.Ordinal) && Guid.TryParseExact(project[3..],"N",out _))
            throw new ArgumentException("这个项目已有派工编号，请沿用原 draftId 和 revision。");
        var path=Path.Combine(ProjectCoordinator.DataRoot(options),"projects",ProjectCoordinator.ProjectScope(project));
        if (!File.Exists(Path.Combine(path,"project.sqlite"))) throw new ArgumentException("找不到已发布的原项目。");
        var board=new ProjectStore(path,true);
        var (plan,tasks)=board.PublishedBy(options.Side!);
        var remote=tasks.Select(t=>t.Assignee).Where(a=>a!=plan.Owner).Distinct().ToArray();
        if (remote.Length!=1) throw new ArgumentException("旧任务板自动恢复需要唯一的对端角色，多宿主计划请先按原分工核对目标。");
        if (board.MemberHost(remote[0]) is {} registered && registered!="codex")
            throw new InvalidOperationException("该角色已经在 "+registered+" 加入，无法作为 Codex 的原工作者唤起。");
        var chats=await CodexAppServer.DiscoverAsync(workspace,ct,projects.CodexDiscovery);
        var draft=catalog.SaveDraft(project,plan.Owner,plan.Plan,plan.Context,tasks,null,null,null,workspace,
            codexChats:chats,publishedBoard:true,reasoningEffort:reasoningEffort);
        return Confirm(draft.DraftId,draft.Revision);
    }

    public async Task<ConfirmedPlan> ExecuteSelectedAsync(string? draftId,int? revision,string? project,string? workspace,CancellationToken ct,string? reasoningEffort=null)
    {
        if (draftId is not null && revision is not null && project is null && workspace is null)
            return await ExecuteAsync(draftId,revision.Value,ct,reasoningEffort);
        if (project is null || workspace is null || draftId is not null || revision is not null)
            throw new ArgumentException("请传草案的 draftId、revision，或已发布原项目的 project、workspace。");
        var run=await ConfirmPublishedAsync(project,workspace,ct,reasoningEffort);
        var lead=await projects.JoinAsync(run.Progress.RunProject,run.Coordinator,ct);
        return new(lead.Member,run.Progress,run.Desktop);
    }

    public async Task<ConfirmedPlan> ExecuteAsync(string draftId,int revision,CancellationToken ct,string? reasoningEffort=null)
    {
        ct.ThrowIfCancellationRequested();
        var run=Confirm(draftId,revision,reasoningEffort);
        var lead=await projects.JoinAsync(run.Progress.RunProject,run.Coordinator,ct);
        return new(lead.Member,run.Progress,run.Desktop);
    }

    public PlanProgress Status(string draftId)
    {
        RequirePlanner();
        var queue=ForPlan(draftId);
        var progress=queue.Status(draftId);
        queue.SavePiPage(progress);
        // The desktop may have exited immediately after a fresh heartbeat at confirmation time.
        EnsureQueuedDesktop(queue,progress);
        return progress;
    }

    public PlanProgress Resume(string draftId,string agent)
    {
        RequirePlanner();
        var queue=ForPlan(draftId);
        var progress=queue.Resume(draftId,ProjectStore.Name(agent));
        queue.SavePiPage(progress);
        EnsureQueuedDesktop(queue,progress);
        return progress;
    }

    private string? EnsureQueuedDesktop(DispatchCatalog queue,PlanProgress progress) =>
        !(options.Pi is not null && queue.Peer=="codex") && progress.State=="running" && !progress.SidecarOnline && progress.Deliveries.Any(d => d.State=="queued" && HarnessHost.Describe(d.Host).NativeChatWake)
            && queue.ClaimDesktopStart() ? AntigravitySidecar.StartDesktop() : null;

    public async Task<ProjectMember> StartAsync(string ticket,CancellationToken ct)
    {
        RequirePlanner();
        var sender=new DispatchCatalog(ProjectCoordinator.DataRoot(options),origin:catalog.Peer);
        var (plan,job) = sender.ReadTicket(ticket);
        RequireHost(plan.Content.Targets.Single(t=>t.Agent==job.Agent).Host);
        if (options.Side=="codex" && Environment.GetEnvironmentVariable("CODEX_THREAD_ID") is { Length:>0 } caller &&
            !string.Equals(caller,job.Chat,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("工作票据属于另一个 Codex 聊天。");
        var member = await projects.JoinAsync(plan.RunProject,job.Agent,ct);
        sender.Started(job);
        return member;
    }

    public PlanProgress Retry(string draftId,string agent)
    {
        RequirePlanner();
        var queue=ForPlan(draftId);
        if (queue.ReadDraft(draftId).Content.Targets.Any(t=>t.Host=="pi" && t.Agent==agent))
            return Resume(draftId,agent);
        queue.Retry(draftId,agent);
        DispatchSignal.Notify(ProjectCoordinator.DataRoot(options),DispatchSignal.ForOrigin(queue.Origin));
        return queue.Status(draftId);
    }
}
