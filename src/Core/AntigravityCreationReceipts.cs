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
        // Unrelated prompts still reserve their chat. Require a unique mapping in both directions.
        var options = new EnumerationOptions { AttributesToSkip=FileAttributes.ReparsePoint, IgnoreInaccessible=false };
        var links = (from file in new DirectoryInfo(events).EnumerateFiles("*.json", options)
                     let receipt=Read(file) where receipt.HasValue
                     select (Job:issued.GetValueOrDefault(receipt.Value.Prompt),receipt.Value.Chat)).Distinct().ToList();
        var byChat=links.ToLookup(link=>link.Chat,link=>link.Job?.Chat);
        int bound=0;
        foreach (var route in links.Where(link=>link.Job!=null).GroupBy(link=>link.Job!.Chat))
        {
            var (job,chat)=route.First();
            if (route.All(m=>m.Chat==chat) && byChat[chat].All(r=>r==route.Key) && catalog.BindCreationReceipt(job!,chat)) bound++;
        }
        return bound;
    }

    private static (string Prompt, string Chat)? Read(FileInfo file)
    {
        try
        {
            using var stream = HostJson.OpenShared(file.FullName);
            if (stream.Length is 0 or > 65536) return null;
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            var created = root.Child("payload").Child("newConversation");
            return root.Text("error") == "" && created.Text("prompt") is {} prompt &&
                HostJson.ChatId(created.Text("conversationId")) is {} chat ? (prompt, chat) : null;
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException) { return null; }
    }
}
