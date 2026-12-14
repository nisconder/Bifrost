using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace HarnessBridge;

public sealed record ProjectChange(string State, int RemoteAcks, long? Sequence = null,PlanProgress? Dispatch=null);

public sealed class ProjectCoordinator(LaunchOptions options) : IAsyncDisposable
{
    private sealed class Board(string directory)
    {
        internal readonly ProjectStore Store = new(directory);
        private TaskCompletionSource pulse = NewSignal();
        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Listen() => Volatile.Read(ref pulse).Task;
        internal void Wake() => Interlocked.Exchange(ref pulse,NewSignal()).TrySetResult();
    }

    private sealed record Participant(string Project, string Name, Board Board);
    public static string DataRoot(LaunchOptions options) => options.Data ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HarnessBridge");
    internal static string ProjectScope(string project) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProjectStore.Name(project))))[..32];
    private readonly string root = Path.Combine(DataRoot(options),"projects");
    private readonly ConcurrentDictionary<string,Lazy<Board>> boards = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string,Participant> members = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim startup = new(1);
    internal CodexClientStandby CodexDiscovery { get; }=new();
    private ProjectTransport? transport;

    private Board OpenBoard(string project) => boards.GetOrAdd(project,id =>
        new Lazy<Board>(() => new Board(Path.Combine(root,id)))).Value;

    private async Task<ProjectTransport> TransportAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref transport) is { } current) return current;
        await startup.WaitAsync(ct);
        try
        {
            transport ??= await ProjectTransport.OpenAsync(id =>
            {
                if (boards.TryGetValue(id,out var board) && board.IsValueCreated) board.Value.Wake();
            },ct);
            return transport;
        }
        finally { startup.Release(); }
    }

    private string CheckProject(string project,string agent)
    {
        if (!project.StartsWith("HB-",StringComparison.Ordinal) || !Guid.TryParseExact(project[3..],"N",out var managed)) return project;
        string id=managed.ToString("N");
        if (options.Pi is {} pi && !PiSessions.Owns(DataRoot(options),pi))
            throw new InvalidOperationException("当前 Pi 会话尚未连接或已经失去任务板连接。");
        foreach (string origin in new[]{"codex","antigravity"})
            if (File.Exists(Path.Combine(DataRoot(options),DispatchCatalog.FileName(origin))) &&
                new DispatchCatalog(DataRoot(options),true,origin).CheckManagedJoin(id,agent,options.Side!,options.Pi)) return "HB-"+id;
        throw new InvalidOperationException("当前适配器找不到这个已派工的工程。请在发出该派工的桥实例上按原票据接单。");
    }

    public async Task<ProjectMember> JoinAsync(string project, string agent, CancellationToken ct)
    {
        agent = ProjectStore.Name(agent);
        project = CheckProject(ProjectStore.Name(project),agent);
        string scope = ProjectScope(project);
        var board = OpenBoard(scope);
        var server = await TransportAsync(ct);
        string token = board.Store.Join(agent,options.Side!,server.Route,project);
        string key = scope + "." + token;
        members[key] = new Participant(scope,agent,board);
        return new(project,agent,key);
    }

    private async Task<Participant> ResolveAsync(string key, CancellationToken ct,bool attach=true)
    {
        if (members.TryGetValue(key,out var existing))
        {
            if (options.Pi is {} pi && !PiSessions.Owns(DataRoot(options),pi))
                throw new InvalidOperationException("当前 Pi 会话已经失去任务板连接。");
            return existing;
        }
        if (key.Length != 81 || key[32] != '.' || !key[..32].All(Uri.IsHexDigit) || !key[33..].All(Uri.IsHexDigit))
            throw new ArgumentException("请传入 project_join 返回的 member 句柄。");
        string scope = key[..32];
        if (!File.Exists(Path.Combine(root,scope,"project.sqlite"))) throw new ArgumentException("未找到该项目。");
        var board = OpenBoard(scope);
        string name = board.Store.Identify(key[33..],options.Side!);
        if (board.Store.RegisteredName() is { } registered && ProjectScope(CheckProject(registered,name))!=scope)
            throw new InvalidOperationException("旧成员句柄的工程编号不匹配。请在原桥实例重新领取已派工的任务。");
        if (!attach) return new Participant(scope,name,board);
        var server = await TransportAsync(ct);
        board.Store.Attach(name,server.Route);
        var participant = new Participant(scope,name,board);
        return members.GetOrAdd(key,participant);
    }

    public async Task<ProjectView> ContextAsync(string member, CancellationToken ct)
    {
        var p = await ResolveAsync(member,ct);
        return p.Board.Store.Snapshot(p.Name);
    }

    private async Task<ProjectChange> ChangeAsync(string member, Func<ProjectStore,string,(string State,long? Seq)> write,CancellationToken ct,bool attach=true)
    {
        var p = await ResolveAsync(member,ct,attach);
        ct.ThrowIfCancellationRequested();
        var result = write(p.Board.Store,p.Name);
        p.Board.Wake();
        DispatchSignal.BoardChanged(DataRoot(options));
        var server = await TransportAsync(ct);
        var routes = p.Board.Store.Routes().Where(r => r.Instance != server.Route.Instance);
        bool[] receipts = await Task.WhenAll(routes.Select(r => server.NotifyAsync(p.Project,r)));
        return new(result.State,receipts.Count(ok => ok),result.Seq);
    }

    public async Task<ProjectChange> PublishAsync(string member,string plan,string context,WorkItem[] tasks,CancellationToken ct,string? workspace=null,string? reasoningEffort=null)
    {
        var p=await ResolveAsync(member,ct);
        var remote=ProjectStore.ValidateTasks(tasks).Select(t=>t.Assignee).Where(a=>a!=p.Name).Distinct().ToArray();
        bool dispatch=options.Side=="antigravity" && remote.Length==1 &&
            (workspace is not null || (remote[0]=="codex" && !p.Board.Store.HasMember("codex","codex")));
        if (reasoningEffort is not null && DispatchCatalog.NormalizeEffort(reasoningEffort) is not null && !dispatch)
            throw new ArgumentException("向 Codex 工程聊天派工时可指定思考深度。");
        string? project=null;
        if (dispatch)
        {
            if (workspace is null || !Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace))
                throw new ArgumentException("Codex 尚未接单。请在本聊天用本工程的绝对目录 workspace 重试 project_plan，原确认即生效。");
            project=p.Board.Store.BoardName();
        }
        var published=await ChangeAsync(member,(s,a)=>(s.Publish(a,plan,context,tasks),null),ct);
        if (project is null) return published;
        var queued=await new PlanDispatch(options,this).ConfirmPublishedAsync(project,workspace!,ct,reasoningEffort);
        return published with { Dispatch=queued.Progress };
    }
    public Task<ProjectChange> AssignAsync(string member,WorkItem task,CancellationToken ct) =>
        ChangeAsync(member,(s,a) =>
        {
            string id=s.Assign(a,task);
            DispatchCatalog.AssignmentCommitted(DataRoot(options),s.RegisteredName());
            return (id,null);
        },ct);
    public Task<ProjectChange> SendAsync(string member,string key,string text,string? to,string? task,CancellationToken ct,TaskEvidence? evidence=null) =>
        ChangeAsync(member,(s,a) => ("sent",s.Send(a,key,text,to,task,evidence)),ct);
    public Task<ProjectChange> FinishAsync(string member,string task,string result,CancellationToken ct,TaskEvidence? evidence=null,long? reworkEvent=null) =>
        ChangeAsync(member,(s,a) => WithPiWake(s,s.Finish(a,task,result,evidence,reworkEvent)),ct);
    public Task<ProjectChange> ReworkAsync(string member,string task,long completion,string feedback,CancellationToken ct) =>
        ChangeAsync(member,(s,a)=>
        {
            long seq=s.RequestRework(a,task,completion,feedback);
            DispatchCatalog.AssignmentCommitted(DataRoot(options),s.RegisteredName());
            return ("feedback_recorded",seq);
        },ct,attach:false);
    public Task<ProjectChange> BlockAsync(string member,string task,string questionId,string to,string question,CancellationToken ct) =>
        ChangeAsync(member,(s,a) => WithPiWake(s,s.Block(a,task,questionId,to,question)),ct);
    public Task<ProjectChange> AnswerAsync(string member,string questionId,string answer,CancellationToken ct,bool resolved=true) =>
        ChangeAsync(member,(s,a) => WithPiWake(s,s.Answer(a,questionId,answer,resolved)),ct);

    private (string,long?) WithPiWake(ProjectStore board,string state,bool wake=true)
    {
        var data=DataRoot(options);
        if (File.Exists(Path.Combine(data,"pi-sessions.sqlite")) && board.RegisteredName() is {} name &&
            name.StartsWith("HB-",StringComparison.Ordinal) && Guid.TryParseExact(name[3..],"N",out _))
        {
            foreach (string origin in new[]{"codex","antigravity"})
            {
                if (!File.Exists(Path.Combine(data,DispatchCatalog.FileName(origin)))) continue;
                var catalog=new DispatchCatalog(data,true,origin);
                if (!catalog.HasPiParticipant(name[3..])) continue;
                new DispatchCatalog(data,origin:origin).PiChanged(name[3..],wake);
                break;
            }
        }
        return (state,null);
    }
    public Task<ProjectChange> DeferAsync(string member,string task,string[] dependsOn,CancellationToken ct) =>
        ChangeAsync(member,(s,a) => (s.Defer(a,task,dependsOn),null),ct);

    public async Task<WorkTurn> NextAsync(string member,long? after,int waitSeconds,CancellationToken ct)
    {
        if (waitSeconds is < 0 or > 45) throw new ArgumentException("单次阻塞等待可设为 0 至 45 秒。");
        var p = await ResolveAsync(member,ct);
        var deadline = TimeSpan.FromSeconds(waitSeconds);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Arm before reading. A commit between the read and suspension completes this exact signal.
            Task signal = p.Board.Listen();
            var turn = p.Board.Store.Next(p.Name,after);
            if (turn.Status=="work")
            {
                DispatchSignal.Notify(DataRoot(options),DispatchChannel.Progress);
                if (options.Pi is not null) WithPiWake(p.Board.Store,turn.Status,wake:false);
            }
            WorkTurn ForChat(WorkTurn reply)
            {
                if (options.Side is not ("codex" or "antigravity" or "pi") || p.Board.Store.CoordinatedProject(p.Name) is not {} project)
                    return reply;
                string data=DataRoot(options);
                if (options.Pi is not null)
                {
                    foreach (string origin in new[]{"codex","antigravity"})
                    {
                        if (!File.Exists(Path.Combine(data,DispatchCatalog.FileName(origin)))) continue;
                        var progressForPi=new DispatchCatalog(data,true,origin).ProgressForProject(project,p.Name);
                        if (progressForPi?.CoordinatorHost!="pi") continue;
                        if (reply.Events.Count>0) PiSessions.ObserveReturn(data,project,reply.Cursor);
                        return reply with { Chat=progressForPi.Chat };
                    }
                    return reply;
                }
                if (!File.Exists(Path.Combine(data,DispatchCatalog.FileName(options.Side)))) return reply;
                var reader=new DispatchCatalog(data,true,options.Side);
                return reader.ProgressForProject(project,p.Name) is {} progress?reply with {Chat=progress.Chat}:reply;
            }
            if (turn.Status != "idle") return ForChat(turn);
            var remaining = deadline - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) return ForChat(turn with { Status = "timeout" });
            // Recover the interval between a remote commit and a lost wake or a process crash.
            var interval = remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3);
            try { await signal.WaitAsync(interval,ct); }
            catch (TimeoutException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        CodexDiscovery.Dispose();
        if (transport is { } server)
        {
            foreach (var board in boards.Values.Where(b => b.IsValueCreated))
                board.Value.Store.Detach(server.Route.Instance);
            await server.DisposeAsync();
        }
        startup.Dispose();
    }
}
