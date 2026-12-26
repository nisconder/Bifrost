namespace HarnessBridge;

// Each spare has one owner. A late timer callback may retire only its own connection.
internal sealed class CodexClientStandby : IDisposable
{
    private sealed record Entry(string? Folder,Task<CodexAppServer> Client);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource shutdown = new();
    private Timer? expiry;
    private Entry? idle;
    private bool closed;

    internal void Prime(string folder) => Offer(folder,null);

    internal void ReturnDiscovery(CodexAppServer client) => Offer(null,client);

    private void Offer(string? folder,CodexAppServer? client)
    {
        lock (gate)
        {
            if (!closed && idle is null)
            {
                var entry = idle = new Entry(folder, client is null ? OpenSpareAsync(folder!) : Task.FromResult(client));
                expiry = new Timer(_ => Expire(entry),null,30_000,Timeout.Infinite);
                return;
            }
        }
        client?.Dispose();
    }

    private void Expire(Entry entry)
    {
        lock (gate)
        {
            if (!ReferenceEquals(idle,entry)) return;
            Take();
        }
        _ = DiscardAsync(entry);
    }

    private async Task<CodexAppServer> OpenSpareAsync(string folder)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await CodexAppServer.OpenAsync(timeout.Token,folder);
    }

    // Called under the gate. A rented client is no longer subject to standby expiry.
    private Entry? Take()
    {
        expiry?.Dispose();
        var taken = idle;
        (idle,expiry) = (null,null);
        return taken;
    }

    internal async Task<CodexAppServer> RentAsync(string? folder,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Entry? spare;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            spare = idle is not null && string.Equals(idle.Folder,folder,comparison) ? Take() : null;
        }
        if (spare is not null)
        {
            if (folder is not null) Prime(folder);
            try
            {
                var client = await spare.Client.WaitAsync(ct);
                if (client.IsAlive) return client;
                client.Dispose();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = DiscardAsync(spare);
                throw;
            }
            catch (Exception e) when (CodexAppServer.TransportFailure(e)) { /* No user input was issued. */ }
        }
        return await CodexAppServer.OpenAsync(ct,folder);
    }

    private static async Task DiscardAsync(Entry entry)
    {
        try { (await entry.Client).Dispose(); }
        catch (Exception e) when (CodexAppServer.TransportFailure(e)) { }
    }

    public void Dispose()
    {
        Entry? spare;
        lock (gate)
        {
            if (closed) return;
            closed = true;
            spare = Take();
        }
        shutdown.Cancel();
        if (spare is not null) DiscardAsync(spare).GetAwaiter().GetResult();
        shutdown.Dispose();
    }
}
