using System.ComponentModel;
using ModelContextProtocol.Server;

namespace HarnessBridge.Mcp;

public sealed class LocalSession(LaunchOptions options) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private Endpoint? endpoint;

    public Endpoint Connected => Volatile.Read(ref endpoint) ?? throw new InvalidOperationException("请在此对话先调用 connect。");

    public async Task<object> ConnectAsync(string? session, CancellationToken ct)
    {
        var pair = Pair.Create(options.Side!, session ?? options.Session, false, options.Data, options.Port);
        await gate.WaitAsync(ct);
        try
        {
            if (endpoint is not null && endpoint.Pair.Session != pair.Session)
                throw new InvalidOperationException("此适配器已经绑定另一对话配对。");
            endpoint ??= await Endpoint.OpenAsync(pair, ct);
            var peerNotice = await endpoint.ProbeAsync(ct);
            return new { side = pair.Side, session = pair.Session, listening = true, peer = pair.Peer,
                peerReady = peerNotice is null, detail = peerNotice ?? "已连接对端" };
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (endpoint is not null) await endpoint.DisposeAsync();
        gate.Dispose();
    }
}

[McpServerToolType]
public sealed class BridgeTools
{
    [McpServerTool(Name = "connect"), Description("在当前对话启用本机收件端。两边用相同配对名称，首次对端尚未上线时本端仍可收件。")]
    public static Task<object> Connect(LocalSession sessionHost, [Description("双方约定的配对名称，省略时使用配置值。")] string? session = null, CancellationToken ct = default)
        => sessionHost.ConnectAsync(session, ct);

    [McpServerTool(Name = "send"), Description("发送文本并返回持久化回执。人工重试时沿用上次返回的 messageId 和原文。")]
    public static Task<Receipt> Send(LocalSession sessionHost, string text, string? messageId = null, CancellationToken ct = default)
        => sessionHost.Connected.SendAsync(text, messageId, ct);

    [McpServerTool(Name = "inbox"), Description("在原对话查收待回复请求及自己发出任务的新答复。新答复返回一次，待回复请求保留到回复。")]
    public static Task<Mailbox> Inbox(LocalSession sessionHost, CancellationToken ct = default) => sessionHost.Connected.InboxAsync(ct);

    [McpServerTool(Name = "reply"), Description("在收到任务的这一端按 taskId 回复。对方下次调用 inbox 时会收到答复。")]
    public static BridgeMessage Reply(LocalSession sessionHost, string taskId, string text) => sessionHost.Connected.Reply(taskId, text);
}
