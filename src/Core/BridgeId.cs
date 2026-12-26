namespace HarnessBridge;

internal static class BridgeId
{
    internal static string New() => Guid.NewGuid().ToString("N");
    internal static string Ticket(string id) => Guid.ParseExact(id,"N").ToString("N");
    internal static string? Chat(string? value) =>
        Guid.TryParseExact(value,"D",out var id) && id != Guid.Empty ? id.ToString("D") : null;

    internal static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    internal static string Key(string value) => Convert.ToHexString(Digest(value));
}
