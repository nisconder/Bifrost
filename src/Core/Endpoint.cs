using System.Net.Sockets;
using A2A;

namespace HarnessBridge;

public sealed class Endpoint : IAsyncDisposable
{
    private readonly LoopbackAgent server;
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
        http = CreateClient();
        // Discovery is public. Only the separate, fixed-origin RPC client gets a bearer token.
        resolver = new A2ACardResolver(pair.PeerUrl, http);
        server = new(pair.LocalUrl.Port, key, pair.CardName(pair.Side),
            new AgentSkill { Id="mail", Name="接收文本", Description="保存请求，供配对对话查收并回复。", Tags=["text"] },
            new ProtocolMailbox(Store, message => Changed?.Invoke(message)));
    }

    public static Task<Endpoint> OpenAsync(Pair pair, CancellationToken ct = default) => OpenAsync(pair, null, ct);

    internal static async Task<Endpoint> OpenAsync(Pair pair, DelegatingHandler? rpcFilter, CancellationToken ct = default)
    {
        var endpoint = new Endpoint(pair, rpcFilter);
        try { await endpoint.server.StartAsync(ct); return endpoint; }
        catch { await endpoint.DisposeAsync(); throw; }
    }

    private async Task<A2AClient> ResolveAsync(CancellationToken ct)
    {
        if (client is { } ready) return ready;
        await discovery.WaitAsync(ct);
        try
        {
            if (client is not null) return client;
            var card = await resolver.GetAgentCardAsync(ct);
            var expected = new Uri(Pair.PeerUrl, "a2a");
            if (!LoopbackAgent.Supports(card,Pair.CardName(Pair.Peer),expected,exactUrl:false))
                throw new InvalidDataException("对端端口上的 Agent Card 与当前配对不符。");
            return client = new A2AClient(expected, rpcHttp ??= CreateClient(expected));
        }
        finally { discovery.Release(); }
    }

    private HttpClient? rpcHttp;
    private HttpClient CreateClient(Uri? rpc = null)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4) };
        var filter = rpc is null ? null : rpcFilter;
        if (rpc is null) handler.PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2);
        if (filter is not null) filter.InnerHandler = handler;
        var http = new HttpClient((HttpMessageHandler?)filter ?? handler) { BaseAddress = rpc, Timeout = TimeSpan.FromSeconds(6) };
        if (rpc is not null) http.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return http;
    }

    public async Task<string?> ProbeAsync(CancellationToken ct = default) => (await ContactAsync(ct))?.Detail;

    public async Task<Receipt> SendAsync(string body, string? messageId = null, CancellationToken ct = default)
    {
        var row = Store.Register(false, messageId ?? Guid.NewGuid().ToString("N"), body);
        if (row.TaskId is not null) return new(row.MessageId, row.TaskId, row.State, Delivery.Label(row.State));
        string? taskId = null;
        var failure = await ContactAsync(ct, async peer =>
        {
            var result = await peer.SendMessageAsync(new SendMessageRequest
            {
                Message = new Message { MessageId = row.MessageId, Role = Role.User, Parts = [Part.FromText(body)] },
                Configuration = new SendMessageConfiguration { ReturnImmediately = true, HistoryLength = 0 }
            }, ct);
            var task = result.Task;
            if (task is null || string.IsNullOrEmpty(task.Id)) throw new InvalidDataException("对端未返回任务号。");
            Store.SetDelivery(row.MessageId, Delivery.Delivered, task.Id, task.ContextId);
            taskId = task.Id;
        }, sending:true);
        if (failure is {} error) Store.SetDelivery(row.MessageId,error.State);
        var (state,detail) = failure ?? (Delivery.Delivered, "已送达");
        Changed?.Invoke(row with { State = state, TaskId = taskId });
        return new(row.MessageId,taskId,state,detail);
    }

    public BridgeMessage Reply(string taskId, string body)
    {
        var saved = Store.Reply(taskId, body);
        Changed?.Invoke(saved);
        return saved;
    }

    public async Task<Mailbox> InboxAsync(CancellationToken ct = default)
    {
        var pending = Store.PendingOutgoing();
        if (pending.Count == 0) return Store.ReadInbox(null);
        var failure = await ContactAsync(ct, async peer =>
        {
            foreach (var item in pending)
            {
                var task = await peer.GetTaskAsync(new GetTaskRequest { Id = item.TaskId!, HistoryLength = 0 }, ct);
                if (task.Id != item.TaskId) throw new InvalidDataException("任务号不匹配。");
                if (task.Status.State == TaskState.Completed && task.Artifacts is { Count: > 0 })
                    Store.SaveResult(task.Id, string.Concat(task.Artifacts.SelectMany(a => a.Parts).Select(p => p.Text)));
            }
        });
        return Store.ReadInbox(failure?.Detail);
    }

    private async Task<(string State,string Detail)?> ContactAsync(CancellationToken ct,
        Func<A2AClient,Task>? request = null, bool sending = false)
    {
        A2AClient? peer = null;
        try
        {
            peer = await ResolveAsync(ct);
            if (request is not null) await request(peer);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or A2AException or IOException or InvalidDataException or OperationCanceledException)
        {
            client = null;
            var failure = Explain(ex);
            // Failure during discovery cannot mean that the message was delivered.
            return sending && peer is null && failure.State == Delivery.Uncertain ? (Delivery.Offline, "对端离线") : failure;
        }
    }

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
        try { await server.DisposeAsync(); }
        finally { http.Dispose(); rpcHttp?.Dispose(); }
    }
}
