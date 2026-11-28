using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using A2A;
using A2A.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HarnessBridge;

public sealed class Endpoint : IAsyncDisposable
{
    private readonly WebApplication server;
    private readonly HttpClient http;
    private readonly A2ACardResolver resolver;
    private readonly string key;
    private readonly DelegatingHandler? rpcFilter;
    private readonly SemaphoreSlim discovery = new(1);
    private volatile A2AClient? client;
    public Pair Pair { get; }
    public MailStore Store { get; }
    public event Action<BridgeMessage>? Changed;

    private Endpoint(Pair pair, DelegatingHandler? rpcFilter)
    {
        Pair = pair;
        this.rpcFilter = rpcFilter;
        key = pair.GetKey();
        Store = new MailStore(pair.DatabasePath);
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(4), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2) })
            { Timeout = TimeSpan.FromSeconds(6) };
        // Discovery is public. Only the separate, fixed-origin RPC client gets a bearer token.
        resolver = new A2ACardResolver(pair.PeerUrl, http);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, pair.LocalUrl.Port));
        server = builder.Build();
        var expected = Encoding.UTF8.GetBytes("Bearer " + key);
        server.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/a2a") &&
                !CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString())))
            {
                context.Response.StatusCode = 401;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
            await next();
        });
        server.MapWellKnownAgentCard(CreateCard(pair));
        server.MapA2A(new ProtocolMailbox(Store, message => Changed?.Invoke(message)), "/a2a");
    }

    public static Task<Endpoint> OpenAsync(Pair pair, CancellationToken ct = default) => OpenAsync(pair, null, ct);

    internal static async Task<Endpoint> OpenAsync(Pair pair, DelegatingHandler? rpcFilter, CancellationToken ct = default)
    {
        var endpoint = new Endpoint(pair, rpcFilter);
        try { await endpoint.server.StartAsync(ct); return endpoint; }
        catch { await endpoint.DisposeAsync(); throw; }
    }

    private static AgentCard CreateCard(Pair pair) => new()
    {
        Name = pair.CardName(pair.Side), Description = "本机双向文本收件箱", Version = "1.0.0",
        SupportedInterfaces = [new AgentInterface { Url = new Uri(pair.LocalUrl, "a2a").AbsoluteUri, ProtocolVersion = "1.0", ProtocolBinding = "JSONRPC" }],
        Capabilities = new(), DefaultInputModes = ["text/plain"], DefaultOutputModes = ["text/plain"],
        Skills = [new AgentSkill { Id = "mail", Name = "接收文本", Description = "保存请求，供配对对话查收并回复。", Tags = ["text"] }],
        SecuritySchemes = new() { ["pair"] = new SecurityScheme { HttpAuthSecurityScheme = new HttpAuthSecurityScheme { Scheme = "Bearer" } } },
        SecurityRequirements = [new SecurityRequirement { Schemes = new() { ["pair"] = new StringList() } }]
    };

    private async Task<A2AClient> ResolveAsync(CancellationToken ct)
    {
        if (client is { } ready) return ready;
        await discovery.WaitAsync(ct);
        try
        {
            if (client is not null) return client;
            var card = await resolver.GetAgentCardAsync(ct);
            var expected = new Uri(Pair.PeerUrl, "a2a");
            if (card.Name != Pair.CardName(Pair.Peer) || !card.SupportedInterfaces.Any(i =>
                    i.ProtocolVersion == "1.0" && i.ProtocolBinding == "JSONRPC" && Uri.TryCreate(i.Url, UriKind.Absolute, out var url) && url == expected))
                throw new InvalidDataException("对端端口上的 Agent Card 与当前配对不符。");
            client = new A2AClient(expected, rpcHttp ??= CreateRpcClient(expected));
            return client;
        }
        finally { discovery.Release(); }
    }

    private HttpClient? rpcHttp;
    private HttpClient CreateRpcClient(Uri expected)
    {
        var transport = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4) };
        if (rpcFilter is not null) rpcFilter.InnerHandler = transport;
        var rpc = new HttpClient((HttpMessageHandler?)rpcFilter ?? transport) { BaseAddress = expected, Timeout = TimeSpan.FromSeconds(6) };
        rpc.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return rpc;
    }

    public async Task<string?> ProbeAsync(CancellationToken ct = default)
    {
        try { await ResolveAsync(ct); return null; }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsPeerFailure(ex)) { client = null; return Explain(ex).Detail; }
    }

    public async Task<Receipt> SendAsync(string body, string? messageId = null, CancellationToken ct = default)
    {
        var row = Store.Register(false, messageId ?? Guid.NewGuid().ToString("N"), body);
        if (row.TaskId is not null) return new(row.MessageId, row.TaskId, row.State, Delivery.Label(row.State));
        Receipt receipt;
        bool submitted = false;
        try
        {
            var peer = await ResolveAsync(ct);
            submitted = true;
            var result = await peer.SendMessageAsync(new SendMessageRequest
            {
                Message = new Message { MessageId = row.MessageId, Role = Role.User, Parts = [Part.FromText(body)] },
                Configuration = new SendMessageConfiguration { ReturnImmediately = true, HistoryLength = 0 }
            }, ct);
            var task = result.Task;
            if (task is null || string.IsNullOrEmpty(task.Id)) throw new InvalidDataException("对端未返回任务号。");
            Store.SetDelivery(row.MessageId, Delivery.Delivered, task.Id, task.ContextId);
            receipt = new(row.MessageId, task.Id, Delivery.Delivered, "已送达");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsPeerFailure(ex))
        {
            client = null;
            var failure = Explain(ex);
            // Discovery failed before SendMessage was issued. There is no ambiguous delivery.
            if (!submitted && failure.State == Delivery.Uncertain)
                failure = (Delivery.Offline, "对端离线");
            Store.SetDelivery(row.MessageId, failure.State);
            receipt = new(row.MessageId, null, failure.State, failure.Detail);
        }
        Changed?.Invoke(row with { State = receipt.State, TaskId = receipt.TaskId });
        return receipt;
    }

    public BridgeMessage Reply(string taskId, string body)
    {
        var saved = Store.Reply(taskId, body);
        Changed?.Invoke(saved);
        return saved;
    }

    public async Task<Mailbox> InboxAsync(CancellationToken ct = default)
    {
        string? notice = null;
        var pending = Store.PendingOutgoing();
        if (pending.Count > 0)
        {
            try
            {
                var peer = await ResolveAsync(ct);
                foreach (var item in pending)
                {
                    var task = await peer.GetTaskAsync(new GetTaskRequest { Id = item.TaskId!, HistoryLength = 0 }, ct);
                    if (task.Id != item.TaskId) throw new InvalidDataException("任务号不匹配。");
                    if (task.Status.State == TaskState.Completed && task.Artifacts is { Count: > 0 })
                        Store.SaveResult(task.Id, string.Concat(task.Artifacts.SelectMany(a => a.Parts).Select(p => p.Text)));
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && IsPeerFailure(ex)) { client = null; notice = Explain(ex).Detail; }
        }
        return Store.ReadInbox(notice);
    }

    private static bool IsPeerFailure(Exception ex) => ex is HttpRequestException or A2AException or IOException or InvalidDataException or OperationCanceledException;

    private static (string State, string Detail) Explain(Exception ex)
    {
        for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
        {
            if (cause is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return (Delivery.Offline, "对端离线");
            if (cause is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
                return (Delivery.Rejected, "配对认证失败");
        }
        if (ex is InvalidDataException || ex is A2AException { ErrorCode: A2AErrorCode.InvalidParams or A2AErrorCode.InvalidRequest or A2AErrorCode.ContentTypeNotSupported })
            return (Delivery.Rejected, ex.Message);
        return (Delivery.Uncertain, "送达待确认");
    }

    public async ValueTask DisposeAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await server.StopAsync(stop.Token); }
        catch (OperationCanceledException) { }
        finally { await server.DisposeAsync(); http.Dispose(); rpcHttp?.Dispose(); }
    }
}
