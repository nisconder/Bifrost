namespace HarnessBridge;

public sealed record QueuedPlan(string Coordinator,PlanProgress Progress,string? Desktop);
public sealed record WorkOffer(string State,string? DraftId=null,ProjectMember? Participant=null);

public sealed class PlanDispatch(LaunchOptions options,ProjectCoordinator projects)
{
    public const string DraftTool = "plan_draft";
    public const string ExecuteTool = "plan_execute";
    private readonly DispatchCatalog catalog = new(ProjectCoordinator.DataRoot(options),origin:options.Side is "antigravity" or "pi"?"antigravity":"codex");

    private string Root => ProjectCoordinator.DataRoot(options);

    private void RequirePlanner(string? workspace=null)
    {
        RejectStateIf(!HarnessHost.For(options).PlanCoordinator, "此宿主未提供原生派工入口。");
        if (options.Pi is not {} pi) return;
        RejectStateIf(!PiSessions.Owns(Root,pi), "当前 Pi 会话还没有连接此任务板。");
        RejectInputIf(workspace is not null && !CodexAppServer.SameFolder(DispatchCatalog.Folder(workspace),pi.Workspace),
            "该目录与本 Pi 会话的工作区不一致。");
    }

    // The two native queues are indexed by destination. Pi's actual identity stays in the approved plan.
    private DispatchCatalog ForPeer(string? peer) => options.Pi is not null && peer=="antigravity"
        ? new DispatchCatalog(Root) : catalog;

    private (DispatchCatalog Queue,PlanProposal Draft) ForPlan(string draftId,string? workspace=null)
    {
        RequirePlanner(workspace);
        var plan=options.Pi is null ? catalog.ReadDraft(draftId) : catalog.FindDraft(draftId);
        var source=plan is null ? ForPeer("antigravity") : catalog;
        plan??=source.ReadDraft(draftId);
        RejectStateIf(plan.Content.CoordinatorHost!=options.Side ||
            (options.Pi is {} pi && !DispatchCatalog.MatchesPi(plan,plan.Content.Coordinator,pi)), "请在原发起会话处理此计划。");
        return (source,plan);
    }

    // Validate the issuing chat's current roots again before an existing Pi plan can launch.
    public string? PiWorkspaceFor(string draftId)
    {
        var (_,draft)=ForPlan(draftId);
        return draft.Content.Targets.Any(t=>t.Host=="pi") ? draft.Content.Workspace : null;
    }

    // Operator entry point. A grant is for one already approved run and its original workspace.
    public void AllowWorkspace(string id,string workspace)
    {
        RequireHost("antigravity");
        var run=catalog.ReadDraft(id);
        RejectInputIf(run.State!="running" || !Directory.Exists(workspace) || !CodexAppServer.SameFolder(run.Content.Workspace,workspace),
            "仅可授权正在运行的原计划所绑定的确切工程目录。");
        catalog.AllowWorkspace(id,DispatchCatalog.Folder(workspace));
        DispatchSignal.BoardChanged(Root);
    }

    private void RequireHost(string host) =>
        RejectStateIf(options.Side != host, "应在 " + host + " 的原聊天中调用此工具。");

    private List<WorkspaceChat> Discover(string folder) =>
        CodexAppServer.DiscoverAsync(folder,CancellationToken.None,projects.CodexDiscovery).GetAwaiter().GetResult();

    public PlanProposal Draft(string project,string plan,string context,WorkItem[] tasks,ChatTarget[]? targets,
        string coordinator,string? draftId,int? baseRevision,string? workspace=null,DivisionPreview? division=null,string? workspaceAccess=null,string? reasoningEffort=null,string? model=null)
    {
        workspace??=options.Pi?.Workspace;
        if (draftId is null) RequirePlanner(workspace);
        if (draftId is null && options.Side!="pi" && coordinator!="pi" && tasks.Any(t=>t.Assignee=="pi") &&
            targets?.Any(t=>t.Agent=="pi")!=true)
            targets=[..targets??[],new ChatTarget("pi",Host:"pi")];
        var (queue,previous)=draftId is null
            ? (ForPeer(targets?.FirstOrDefault(t=>t.Host=="antigravity")?.Host),null) : ForPlan(draftId,workspace);
        List<WorkspaceChat>? live=null;
        if (queue.Peer=="codex" && tasks.Any(t=>t.Assignee!=coordinator && targets?.Any(x=>x.Agent==t.Assignee && x.Host!="codex")!=true))
        {
            workspace ??= previous?.Content.Workspace;
            RejectInputIf(workspace is null || !Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace),
                "派给 Codex 需要已选定且存在的工程绝对目录 workspace。");
            live=Discover(workspace);
        }
        return queue.SaveDraft(project,coordinator,plan,context,tasks,targets,draftId,baseRevision,workspace,division,live,workspaceAccess:workspaceAccess,reasoningEffort:reasoningEffort,model:model,pi:options.Pi);
    }

    public TargetChoice Targets(string workspace,string agent,string? host=null)
    {
        RequirePlanner(workspace);
        host ??= agent=="pi" && options.Side!="pi" ? "pi":catalog.Peer;
        RejectInputIf(host==options.Side, "请选择对端宿主。");
        if (!HarnessHost.Describe(host).NativeChatWake) return JoinedTarget(Root,workspace,agent,host);
        var live=host=="codex"?Discover(workspace):null;
        return ForPeer(host).Choices(workspace,agent,live);
    }

    public List<WorkspaceRun> Runs(string workspace)
    {
        RequirePlanner(workspace);
        if (options.Pi is not {} pi) return catalog.Runs(workspace);
        return catalog.Runs(workspace,pi.Chat).Concat(ForPeer("antigravity").Runs(workspace,pi.Chat))
            .OrderByDescending(r=>r.Created).Take(20).ToList();
    }

    public async Task<WorkOffer> ListenAsync(string workspace,string? agent,int waitSeconds,CancellationToken ct)
    {
        string folder=DispatchCatalog.Folder(workspace);
        if (agent is not null) agent=ProjectStore.Name(agent);
        RejectInputIf(waitSeconds is <0 or >45, "单次等候时间为 0 至 45 秒。");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var open=(from db in DispatchCatalog.Readers(Root,catalog.Peer).Prepend(catalog)
                      from offer in db.Offers(folder,options.Side!,agent)
                      where options.Side!="pi" || DispatchCatalog.MatchesPi(offer.Draft,offer.Agent,options.Pi)
                      where !db.WorkspaceBoardFinished(offer.Draft)
                      select (offer.Draft,offer.Agent,db.Origin)).ToArray();
            if (agent is null && open.Select(o=>o.Agent).Distinct().ToArray() is { Length:>1 } roles)
                throw new ArgumentException("本目录有多个适合本宿主的角色，请提供 agent："+string.Join("、",roles));
            if (open.Length>0)
            {
                var (draft,role,origin)=open[0];
                var participant=await projects.JoinAsync(draft.RunProject,role,ct);
                new DispatchCatalog(Root,origin:origin).JoinedOffer(draft.DraftId,role);
                return new("joined",draft.DraftId,participant);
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
        var read=DispatchCatalog.Readers(dataRoot,origin).SingleOrDefault();
        string peer=DispatchCatalog.PeerFor(origin);
        host ??= agent=="pi"?"pi":peer;
        if (action=="status") return read?.Status(workspace,readOnly:true) ?? throw new ArgumentException("找不到该发起方的计划数据库。");
        string folder=DispatchCatalog.Folder(workspace);
        agent=ProjectStore.Name(agent);
        if (action=="targets" && !HarnessHost.Describe(host).NativeChatWake) return JoinedTarget(dataRoot,folder,agent,host);
        RejectInputIf(action=="targets" && host!=peer, "请选择对端宿主。");
        if (read?.HasWorkspaceIndex()!=true) read=null;
        var live=action=="targets" && host=="codex"?CodexAppServer.DiscoverAsync(folder,CancellationToken.None).GetAwaiter().GetResult():null;
        return action switch
        {
            "targets" => read?.Choices(folder,agent,live) ?? DispatchCatalog.DefaultTarget(folder,agent,live??[],host),
            "runs" => read?.Runs(folder) ?? [],
            _ => throw new ArgumentException("只读工程查询支持 targets 和 runs。")
        };
    }

    public QueuedPlan Confirm(string draftId,int revision,string? reasoningEffort=null)
    {
        var (queue,draft)=ForPlan(draftId);
        RejectInputIf(reasoningEffort is not null && DispatchCatalog.NormalizeEffort(reasoningEffort)!=draft.Content.ReasoningEffort,
            "请先在草案中修改思考深度，再确认对应版本。");
        var approved = queue.Approve(draftId,revision);
        queue.PublishApproved(approved);
        var progress = queue.Status(approved.DraftId);
        queue.SavePage(progress,"本次进度页暂时无法写入 ");
        return new(approved.Content.Coordinator,progress,EnsureQueuedDesktop(queue,progress));
    }

    public async Task<QueuedPlan> ConfirmPublishedAsync(string project,string workspace,CancellationToken ct,string? reasoningEffort=null)
    {
        RequireHost("antigravity");
        project=ProjectStore.Name(project);
        RejectInputIf(!Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace), "请提供已发布工程的实际绝对目录 workspace。");
        RejectInputIf(ProjectCoordinator.ManagedProject(project) is not null,
            "这个项目已有派工编号，请沿用原 draftId 和 revision。");
        var path=ProjectCoordinator.BoardPath(Root,project);
        RejectInputIf(!File.Exists(Path.Combine(path,"project.sqlite")), "找不到已发布的原项目。");
        var board=new ProjectStore(path,true);
        var (plan,tasks)=board.PublishedBy(options.Side!);
        var remote=ProjectCoordinator.RemoteOwners(tasks,plan.Owner);
        RejectInputIf(remote.Length!=1, "旧任务板自动恢复需要唯一的对端角色，多宿主计划请先按原分工核对目标。");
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
        RejectInputIf(project is null || workspace is null || draftId is not null || revision is not null,
            "请传草案的 draftId、revision，或已发布原项目的 project、workspace。");
        return await JoinConfirmed(await ConfirmPublishedAsync(project,workspace,ct,reasoningEffort),ct);
    }

    public async Task<ConfirmedPlan> ExecuteAsync(string draftId,int revision,CancellationToken ct,string? reasoningEffort=null)
    {
        ct.ThrowIfCancellationRequested();
        return await JoinConfirmed(Confirm(draftId,revision,reasoningEffort),ct);
    }

    private async Task<ConfirmedPlan> JoinConfirmed(QueuedPlan run, CancellationToken ct)
    {
        var lead=await projects.JoinAsync(run.Progress.RunProject,run.Coordinator,ct);
        return new(lead.Member,run.Progress,run.Desktop);
    }

    private enum Request { Status,Resume,Retry }
    public PlanProgress Status(string draftId) => Refresh(draftId,Request.Status);
    public PlanProgress Resume(string draftId,string agent) => Refresh(draftId,Request.Resume,agent);
    public PlanProgress Retry(string draftId,string agent) => Refresh(draftId,Request.Retry,agent);

    private PlanProgress Refresh(string draftId,Request request,string agent="")
    {
        var (queue,draft)=ForPlan(draftId);
        // A Pi retry resumes the existing offer. Only a native ticket goes back to the desktop queue.
        if (request==Request.Retry && !draft.Content.Targets.Any(t=>t.Host=="pi" && t.Agent==agent))
        {
            queue.Retry(draftId,agent);
            DispatchSignal.Notify(Root,DispatchSignal.ForOrigin(queue.Origin));
            return queue.Status(draftId);
        }
        var progress=request==Request.Status ? queue.Status(draftId) : queue.Resume(draftId,ProjectStore.Name(agent));
        queue.SavePiPage(progress);
        // The desktop may have exited immediately after a fresh heartbeat at confirmation time.
        EnsureQueuedDesktop(queue,progress);
        return progress;
    }

    private string? EnsureQueuedDesktop(DispatchCatalog queue,PlanProgress progress) =>
        !(options.Pi is not null && queue.Peer=="codex") && progress.State=="running" && !progress.SidecarOnline && progress.Deliveries.Any(d => d.State=="queued" && HarnessHost.Describe(d.Host).NativeChatWake)
            && queue.ClaimDesktopStart() ? AntigravitySidecar.StartDesktop() : null;

    public async Task<ProjectMember> StartAsync(string ticket,CancellationToken ct)
    {
        RequirePlanner();
        var sender=new DispatchCatalog(Root,origin:catalog.Peer);
        var (plan,job) = sender.ReadTicket(ticket);
        RequireHost(plan.Content.Target(job.Agent).Host);
        RejectStateIf(options.Side=="codex" && Environment.GetEnvironmentVariable("CODEX_THREAD_ID") is { Length:>0 } caller &&
            !string.Equals(caller,job.Chat,StringComparison.OrdinalIgnoreCase), "工作票据属于另一个 Codex 聊天。");
        var member = await projects.JoinAsync(plan.RunProject,job.Agent,ct);
        sender.Started(job);
        return member;
    }
}
