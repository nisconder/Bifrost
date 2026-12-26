namespace HarnessBridge;

// Optional host fields can be absent or have a different shape across client versions.
// Required protocol fields still use GetProperty so malformed responses fail explicitly.
internal static class HostJson
{
    // The host appends to these files and can replace them while a reader is active.
    internal static FileStream OpenShared(string path) =>
        File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);

    // Native logs and compact tool arguments can be truncated while being written.
    internal static JsonElement ParseOptional(string text)
    {
        try { return JsonElement.Parse(text); }
        catch (JsonException) { return default; }
    }

    internal static JsonElement Child(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;

    // Some fields are optional, but a present value of the wrong type is a protocol error.
    internal static string? OptionalString(this JsonElement value,string name) =>
        value.TryGetProperty(name,out var field) ? field.GetString() : null;

    internal static string? Text(this JsonElement value, string name) =>
        value.Child(name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
}
