namespace HarnessBridge;

// Optional host fields can be absent or have a different shape across client versions.
// Required protocol fields still use GetProperty so malformed responses fail explicitly.
internal static class HostJson
{
    internal static JsonElement Child(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;

    internal static string? Text(this JsonElement value, string name) =>
        value.Child(name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;

    internal static string? ChatId(string? value) =>
        Guid.TryParseExact(value,"D",out var id) && id != Guid.Empty ? id.ToString("D") : null;
}
