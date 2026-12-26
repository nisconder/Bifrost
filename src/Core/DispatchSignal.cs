using System.Security.Cryptography;
using System.Text;

namespace HarnessBridge;

internal enum DispatchChannel { ToAntigravity, ToCodex, Returns, Progress, Grok, Pi }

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
        foreach (var channel in Enum.GetValues<DispatchChannel>()) Notify(root,channel);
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

// Each in-flight delivery owns its ticket (or return chat) until it has finished.
// The durable claim runs only when we have a slot, and completion wakes the pump.
internal sealed class DispatchPump(DispatchSignal signal)
{
    internal const int Capacity = 4;
    private readonly Dictionary<string,Task> active = new(StringComparer.Ordinal);
    internal bool HasRoom => active.Count < Capacity;
    internal IReadOnlyCollection<string> Keys => active.Keys;

    internal void Start(string key, Func<Task> send)
    {
        async Task Run()
        {
            try { await send(); }
            finally { signal.Set(); }
        }
        active.Add(key,Run());
    }

    internal async Task ProcessAsync(Action<DispatchPump> fill, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var (key,task) in active.Where(pair => pair.Value.IsCompleted).ToArray())
                {
                    await task;
                    active.Remove(key);
                }
                fill(this);
                await signal.WaitAsync(TimeSpan.FromSeconds(2), stop);
            }
        }
        finally { await Task.WhenAll(active.Values); }
    }

    internal static async Task RunAsync(string root, string origin,
        Func<DispatchCatalog,WakeJob,CancellationToken,Task> deliver, CancellationToken stop, PiConnection? pi=null)
    {
        var catalog = new DispatchCatalog(root, origin: origin);
        using var signal = new DispatchSignal(root, DispatchSignal.ForOrigin(origin));
        long nextBeat = 0;
        void Fill(DispatchPump pump)
        {
            if (pi is null && Environment.TickCount64 >= nextBeat)
            {
                catalog.Beat();
                nextBeat = Environment.TickCount64 + 3000;
            }
            catalog.Reconcile(pi);
            // Claim serializes tickets for the same chat across all sidecars.
            while (pump.HasRoom && catalog.Claim(pump.Keys,pi) is {} job)
                pump.Start(job.Ticket, () => deliver(catalog, job, stop));
        }
        try { await new DispatchPump(signal).ProcessAsync(Fill,stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
