using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using A2A;
using A2A.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HarnessBridge;

// Online peers get a standard A2A message. Its only payload is the project identifier:
// recipients read addressed events from the already committed project journal.
internal sealed class ProjectTransport : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly A2AServer protocol;
    private readonly SocketsHttpHandler sockets = new() { AllowAutoRedirect = false, UseProxy = false };
    public ProjectRoute Route { get; private set; }
    private readonly AgentCard card;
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
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback,0));
        app = builder.Build();
        byte[] expected = Encoding.UTF8.GetBytes("Bearer " + Route.Token);
        app.Use(async (ctx,next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/a2a") &&
                !CryptographicOperations.FixedTimeEquals(expected,Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString())))
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            await next();
        });
        card = new AgentCard
        {
            Name=CardName(Route.Instance),Description="唤醒正在等待项目事件的成员",Version="1.0",
            SupportedInterfaces=[new AgentInterface { Url="http://127.0.0.1:0/a2a",ProtocolVersion="1.0",ProtocolBinding="JSONRPC" }],
            Capabilities=new(),DefaultInputModes=["text/plain"],DefaultOutputModes=["text/plain"],
            Skills=[new AgentSkill { Id="wake",Name="项目变更通知",Description="通知已提交的项目事件。",Tags=["coordination"] }],
            SecuritySchemes=new() { ["local"]=new SecurityScheme { HttpAuthSecurityScheme=new HttpAuthSecurityScheme { Scheme="Bearer" } } },
            SecurityRequirements=[new SecurityRequirement { Schemes=new() { ["local"]=new StringList() } }]
        };
        protocol = new A2AServer(new WakeAgent(wake),new InMemoryTaskStore(),new ChannelEventNotifier(),NullLogger<A2AServer>.Instance);
        app.MapWellKnownAgentCard(card);
        app.MapA2A(protocol,"/a2a");
    }

    internal static async Task<ProjectTransport> OpenAsync(Action<string> wake, CancellationToken ct)
    {
        var t = new ProjectTransport(wake);
        try
        {
            await t.app.StartAsync(ct);
            var origin = new Uri(t.app.Urls.Single());
            t.card.SupportedInterfaces[0].Url = new Uri(origin,"a2a").AbsoluteUri;
            t.Route = t.Route with { Port = origin.Port };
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
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or A2AException or System.Text.Json.JsonException)
        { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(limit.Token); }
        catch (OperationCanceledException) { }
        finally { await app.DisposeAsync(); await protocol.DisposeAsync(); sockets.Dispose(); }
    }
}
