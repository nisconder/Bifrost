namespace HarnessBridge;

public static class Delivery
{
    public const string Pending = "pending";
    public const string Delivered = "delivered";
    public const string Offline = "offline";
    public const string Uncertain = "uncertain";
    public const string Rejected = "rejected";
    public const string Replied = "replied";

    public static string Label(string state) => state switch
    {
        Pending => "待发送",
        Delivered => "已送达",
        Offline => "对端离线",
        Uncertain => "送达待确认",
        Rejected => "投递被拒绝",
        Replied => "已回复",
        _ => state
    };
}

public sealed record BridgeMessage(bool Incoming, string MessageId, string? TaskId, string Body,
    string? Reply, string State, string Created, string ContextId, string Updated)
{
    public string DirectionLabel => Incoming ? "收到" : "发出";
    public string StateLabel => Incoming && Reply is null ? "待回复" : Delivery.Label(State);
    public string Preview => Body.ReplaceLineEndings(" ");
}
public sealed record Receipt(string MessageId, string? TaskId, string State, string Detail);
public sealed record Mailbox(IReadOnlyList<BridgeMessage> Requests, IReadOnlyList<BridgeMessage> Replies, string? PeerNotice);
