using System.ComponentModel;
using System.Text.Json;

namespace HarnessBridge;

// At most one unattached transport is idle per owner. Renting transfers exclusive ownership.
internal sealed class CodexClientStandby : IDisposable
{
    private sealed record Entry(string? Folder,Task<CodexAppServer> Connection);
    private readonly object gate=new();
    private readonly Timer timer;
    private readonly CancellationTokenSource shutdown=new();
    private Entry? idle;
    private long expires;
    private bool closed;
    private static readonly TimeSpan Lifetime=TimeSpan.FromSeconds(30);

    internal CodexClientStandby() => timer=new Timer(_=>Expire(),null,Timeout.Infinite,Timeout.Infinite);

    private void Store(Entry entry)
    {
        idle=entry;
        expires=Environment.TickCount64+(long)Lifetime.TotalMilliseconds;
        timer.Change(Lifetime,Timeout.InfiniteTimeSpan);
    }

    internal void Prime(string folder)
    {
        lock (gate)
        {
            if (!closed && idle is null) Store(new(folder,OpenSpareAsync(folder,shutdown.Token)));
        }
    }

    private static async Task<CodexAppServer> OpenSpareAsync(string folder,CancellationToken stop)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await CodexAppServer.OpenAsync(timeout.Token,folder);
    }

    private static bool IsTransportFailure(Exception e) => e is IOException or Win32Exception or OperationCanceledException
        or InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException;

    internal void ReturnDiscovery(CodexAppServer client)
    {
        lock (gate)
        {
            if (!closed && idle is null)
            {
                Store(new(null,Task.FromResult(client)));
                return;
            }
        }
        client.Dispose();
    }

    internal async Task<CodexAppServer> RentAsync(string? folder,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Entry? taken=null;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if (idle is {} entry && string.Equals(entry.Folder,folder,
                OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
            {
                taken=entry;
                idle=null;
                timer.Change(Timeout.Infinite,Timeout.Infinite);
            }
        }
        if (taken is not null)
        {
            // Once a burst is established, overlap the next handshake with the current delivery.
            if (folder is not null) Prime(folder);
            try
            {
                var client=await taken.Connection.WaitAsync(ct);
                if (client.IsAlive) return client;
                client.Dispose();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _=DiscardAsync(taken);
                throw;
            }
            catch (Exception e) when (IsTransportFailure(e))
            { /* A failed speculative start has never sent user input. Start on demand below. */ }
        }
        return await CodexAppServer.OpenAsync(ct,folder);
    }

    private void Expire()
    {
        Entry? expired;
        lock (gate)
        {
            if (idle is null) return;
            long remaining=expires-Environment.TickCount64;
            if (remaining>0)
            {
                timer.Change(remaining,Timeout.Infinite);
                return;
            }
            expired=idle;
            idle=null;
        }
        _=DiscardAsync(expired);
    }

    private static async Task DiscardAsync(Entry entry)
    {
        try { (await entry.Connection).Dispose(); }
        catch (Exception e) when (IsTransportFailure(e)) { }
    }

    public void Dispose()
    {
        Entry? remaining;
        lock (gate)
        {
            if (closed) return;
            closed=true;
            timer.Dispose();
            remaining=idle;
            idle=null;
        }
        shutdown.Cancel();
        if (remaining is not null) DiscardAsync(remaining).GetAwaiter().GetResult();
        shutdown.Dispose();
    }
}
