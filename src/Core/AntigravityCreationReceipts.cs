using System.Text.Json;

namespace HarnessBridge;

// agentapi can acknowledge creation on stdout without printing the UUID. Its own sidecar also receives
// a native event containing the initial prompt and the new conversation ID.
internal sealed class AntigravityCreationReceipts(string events)
{
    private long nextCheck, nextFullScan;
    private DateTime directoryWrite;
    private HashSet<string> previousTickets = [];

    internal static string? RuntimeDirectory(string? data)
    {
        if (string.IsNullOrEmpty(data) || !Path.IsPathFullyQualified(data)) return null;
        var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(data));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(dir.Name,"data",comparison) ? dir.Parent?.FullName : null;
    }

    internal static AntigravityCreationReceipts? FromSidecar(string? data) =>
        RuntimeDirectory(data) is {} runtime ? new(Path.Combine(runtime,"events")) : null;

    internal void Poll(DispatchCatalog catalog)
    {
        long now = Environment.TickCount64;
        if (now < nextCheck) return;
        nextCheck = now + 1000;
        var jobs = catalog.UnboundCreations();
        if (jobs.Count == 0 || !Directory.Exists(events)) return;
        var tickets = jobs.Select(j => j.Ticket).ToHashSet(StringComparer.Ordinal);
        var write = Directory.GetLastWriteTimeUtc(events);
        if (write == directoryWrite && now < nextFullScan && previousTickets.SetEquals(tickets)) return;
        Recover(catalog, jobs, AntigravitySidecar.ConfiguredServerName);
        previousTickets = tickets;
        directoryWrite = write;
        // A file can be observed before the host has finished writing it.
        nextFullScan = now + 30_000;
    }

    internal int Recover(DispatchCatalog catalog, List<WakeJob> jobs, string server)
    {
        if (jobs.Count == 0) return 0;
        var issued = new Dictionary<string, WakeJob>(StringComparer.Ordinal);
        foreach (var job in jobs)
        {
            issued[AntigravitySidecar.Prompt(job, serverName:server)] = job;
            issued[AntigravitySidecar.Prompt(job, legacy:true, serverName:server)] = job;
        }
        var matches = new HashSet<(WakeJob Job, string Chat)>();
        var otherChats = new HashSet<string>(StringComparer.Ordinal);
        var options = new EnumerationOptions { AttributesToSkip=FileAttributes.ReparsePoint, IgnoreInaccessible=false };
        foreach (var file in new DirectoryInfo(events).EnumerateFiles("*.json", options))
        {
            var receipt = Read(file);
            if (receipt is not {} found) continue;
            if (issued.TryGetValue(found.Prompt, out var job)) matches.Add((job, found.Chat));
            else otherChats.Add(found.Chat);
        }
        var routesByChat = matches.ToLookup(m => m.Chat, m => m.Job.Chat);
        int bound = 0;
        foreach (var route in matches.GroupBy(m => m.Job.Chat))
        {
            var (job, chat) = route.First();
            if (otherChats.Contains(chat) || route.Any(m => m.Chat != chat) || routesByChat[chat].Any(r => r != route.Key)) continue;
            if (catalog.BindCreationReceipt(job, chat)) bound++;
        }
        return bound;
    }

    private static (string Prompt, string Chat)? Read(FileInfo file)
    {
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is 0 or > 65536) return null;
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.String || error.GetString() != "" ||
                !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object ||
                !payload.TryGetProperty("newConversation", out var created) || created.ValueKind != JsonValueKind.Object ||
                !created.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String ||
                !created.TryGetProperty("conversationId", out var id) || id.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(id.GetString(), "D", out var guid) || guid == Guid.Empty) return null;
            return (prompt.GetString()!, guid.ToString("D"));
        }
        catch (JsonException) { return null; }
        catch (FileNotFoundException) { return null; }
    }
}
