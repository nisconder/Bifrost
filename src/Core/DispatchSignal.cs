using System.Security.Cryptography;
using System.Text;

namespace HarnessBridge;

internal enum DispatchChannel { ToAntigravity, ToCodex, Returns, Progress }

// Pulses are only hints. The queue, ownership and receipts remain durable in SQLite.
internal sealed class DispatchSignal : IDisposable
{
    private readonly EventWaitHandle pulse;

    private static string Name(string root, DispatchChannel channel)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)));
        return @"Local\HarnessBridge-" + key + "-" + channel;
    }

    internal static DispatchChannel ForOrigin(string origin) =>
        origin == "codex" ? DispatchChannel.ToAntigravity : DispatchChannel.ToCodex;

    internal DispatchSignal(string root, DispatchChannel channel)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                pulse = new EventWaitHandle(false, EventResetMode.AutoReset, Name(root, channel));
                return;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        pulse = new EventWaitHandle(false, EventResetMode.AutoReset);
    }

    internal static void Notify(string root, DispatchChannel channel)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Name(root, channel), out var signal)) return;
            using (signal) signal.Set();
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    internal static void BoardChanged(string root)
    {
        Notify(root, DispatchChannel.ToCodex);
        Notify(root, DispatchChannel.ToAntigravity);
        Notify(root, DispatchChannel.Returns);
        Notify(root, DispatchChannel.Progress);
    }

    internal void Set() => pulse.Set();

    internal async Task WaitAsync(TimeSpan fallback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(pulse,
            (_, _) => ready.TrySetResult(), null, fallback, executeOnlyOnce: true);
        try
        {
            await ready.Task.WaitAsync(ct);
        }
        finally { registration.Unregister(null); }
    }

    public void Dispose() => pulse.Dispose();
}

internal static class DispatchPump
{
    internal const int Capacity = 4;

    internal static async Task RunAsync(string root, string origin,
        Func<DispatchCatalog,WakeJob,CancellationToken,Task> deliver, CancellationToken stop)
    {
        var catalog = new DispatchCatalog(root, origin: origin);
        using var signal = new DispatchSignal(root, DispatchSignal.ForOrigin(origin));
        var active = new Dictionary<string,Task>(StringComparer.Ordinal);
        long nextBeat = 0;
        async Task Deliver(WakeJob job)
        {
            try { await deliver(catalog, job, stop); }
            finally { signal.Set(); }
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (Environment.TickCount64 >= nextBeat)
                {
                    catalog.Beat();
                    nextBeat = Environment.TickCount64 + 3000;
                }
                foreach (string ticket in active.Keys.Where(t => active[t].IsCompleted).ToArray())
                {
                    await active[ticket];
                    active.Remove(ticket);
                }
                catalog.Reconcile();
                // Claim serializes tickets for the same chat across all sidecars.
                while (active.Count < Capacity && catalog.Claim(active.Keys) is {} job)
                    active.Add(job.Ticket, Deliver(job));
                await signal.WaitAsync(TimeSpan.FromSeconds(2), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await Task.WhenAll(active.Values); }
    }
}
