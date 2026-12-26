using System.Net.Http.Headers;
using A2A;
using Microsoft.Extensions.Logging.Abstractions;

namespace HarnessBridge;

// Online peers get a standard A2A message. Its only payload is the project identifier:
// recipients read addressed events from the already committed project journal.
internal sealed class ProjectTransport : IAsyncDisposable
{
    private readonly LoopbackAgent app;
    private readonly A2AServer protocol;
    private readonly SocketsHttpHandler sockets = new() { AllowAutoRedirect = false, UseProxy = false };
    public ProjectRoute Route { get; private set; }
    private static string CardName(string instance) => "HarnessBridge/project/" + instance;

    private sealed class WakeAgent(Action<string> wake) : IAgentHandler
    {
        public async Task ExecuteAsync(RequestContext context, AgentEventQueue queue, CancellationToken ct)
        {
            if (context.UserText != "work changed" || context.ContextId.Length != 32)
                throw new A2AException("无效的项目通知。",A2AErrorCode.InvalidParams);
            wake(context.ContextId);
            await new MessageResponder(queue,context.ContextId).ReplyAsync("received",cancellationToken:ct);
        }
    }

    private ProjectTransport(Action<string> wake)
    {
        Route = new(0,Guid.NewGuid().ToString("N"),Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        protocol = new A2AServer(new WakeAgent(wake),new InMemoryTaskStore(),new ChannelEventNotifier(),NullLogger<A2AServer>.Instance);
        app = new(0, Route.Token, CardName(Route.Instance),
            new AgentSkill { Id="wake", Name="项目变更通知", Description="通知已提交的项目事件。", Tags=["coordination"] }, protocol);
    }

    internal static async Task<ProjectTransport> OpenAsync(Action<string> wake, CancellationToken ct)
    {
        var t = new ProjectTransport(wake);
        try
        {
            t.Route = t.Route with { Port = await t.app.StartAsync(ct) };
            return t;
        }
        catch { await t.DisposeAsync(); throw; }
    }

    internal async Task<bool> NotifyAsync(string project, ProjectRoute peer)
    {
        if (peer.Port is < 1 or > 65535) return false;
        var origin = new Uri($"http://127.0.0.1:{peer.Port}/");
        var rpc = new Uri(origin,"a2a");
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var client = new HttpClient(sockets,disposeHandler:false);
        try
        {
            var remote = await new A2ACardResolver(origin,client).GetAgentCardAsync(ct.Token);
            if (remote.Name != CardName(peer.Instance) || !remote.SupportedInterfaces.Any(x =>
                x.Url == rpc.AbsoluteUri && x.ProtocolBinding == "JSONRPC" && x.ProtocolVersion == "1.0")) return false;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",peer.Token);
            var reply = await new A2AClient(rpc,client).SendMessageAsync(new SendMessageRequest
            {
                Message=new Message { Role=Role.User,MessageId=Guid.NewGuid().ToString("N"),ContextId=project,Parts=[Part.FromText("work changed")] }
            },ct.Token);
            return reply.Message?.Parts.FirstOrDefault()?.Text == "received";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or A2AException or JsonException)
        { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        try { await app.DisposeAsync(); }
        finally { await protocol.DisposeAsync(); sockets.Dispose(); }
    }
}
