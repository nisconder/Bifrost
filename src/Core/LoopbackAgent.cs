using A2A;
using A2A.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HarnessBridge;

// Failed or cancelled initialization leaves the next caller free to try again.
internal sealed class Connection<T> : IDisposable where T:class
{
    private readonly SemaphoreSlim gate=new(1);
    internal volatile T? Current;

    internal async ValueTask<T> GetAsync(Func<CancellationToken,Task<T>> open,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return Current ??= await open(ct); }
        finally { gate.Release(); }
    }

    public void Dispose() => gate.Dispose();
}

// Cards are public. Only authenticated requests may reach the local JSON-RPC endpoint.
internal sealed class LoopbackAgent : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly AgentCard card;

    internal LoopbackAgent(int port, string token, string name, AgentSkill skill, IA2ARequestHandler handler)
    {
        bool mail = skill.Id == "mail";
        string scheme = mail ? "pair" : "local";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback,port));
        app = builder.Build();
        byte[] expected = Encoding.UTF8.GetBytes("Bearer " + token);
        app.Use(async (ctx,next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/a2a") ||
                CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString())))
                await next();
            else
            {
                ctx.Response.StatusCode = 401;
                if (mail) ctx.Response.Headers.WWWAuthenticate = "Bearer";
            }
        });
        card = new AgentCard {
            Name=name, Description=mail ? "本机双向文本收件箱" : "唤醒正在等待项目事件的成员", Version=mail ? "1.0.0" : "1.0",
            SupportedInterfaces=[new AgentInterface { Url=$"http://127.0.0.1:{port}/a2a", ProtocolVersion="1.0", ProtocolBinding="JSONRPC" }],
            Capabilities=new(), DefaultInputModes=["text/plain"], DefaultOutputModes=["text/plain"], Skills=[skill],
            SecuritySchemes=new() { [scheme]=new SecurityScheme { HttpAuthSecurityScheme=new HttpAuthSecurityScheme { Scheme="Bearer" } } },
            SecurityRequirements=[new SecurityRequirement { Schemes=new() { [scheme]=new StringList() } }]
        };
        app.MapWellKnownAgentCard(card);
        app.MapA2A(handler,"/a2a");
    }

    internal static bool Supports(AgentCard card,string name,Uri rpc,bool exactUrl) =>
        card.Name==name && card.SupportedInterfaces.Any(i=>i.ProtocolVersion=="1.0" && i.ProtocolBinding=="JSONRPC" &&
            (exactUrl ? i.Url==rpc.AbsoluteUri : Uri.TryCreate(i.Url,UriKind.Absolute,out var url) && url==rpc));

    internal async Task<T> StartAsync<T>(T owner,CancellationToken ct,Action<int>? bound=null) where T:IAsyncDisposable
    {
        try
        {
            await app.StartAsync(ct);
            var origin=new Uri(app.Urls.Single());
            card.SupportedInterfaces[0].Url=new Uri(origin,"a2a").AbsoluteUri;
            bound?.Invoke(origin.Port);
            return owner;
        }
        catch { await owner.DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(limit.Token); }
        catch (OperationCanceledException) { }
        finally { await app.DisposeAsync(); }
    }
}
