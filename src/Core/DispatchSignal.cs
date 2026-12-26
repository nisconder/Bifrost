namespace HarnessBridge;

internal enum DispatchChannel { ToAntigravity, ToCodex, Returns, Progress, Grok, Pi }

// Pulses are only hints. The queue, ownership and receipts remain durable in SQLite.
internal sealed class DispatchSignal : IDisposable
{
    private readonly EventWaitHandle pulse;

    internal static DispatchChannel ForOrigin(string origin) =>
        origin == "codex" ? DispatchChannel.ToAntigravity : DispatchChannel.ToCodex;

    // A different account can own the named handle. Both sides then rely on the normal polling fallback.
    private static EventWaitHandle? ListenOrNotify(string root,bool listen,params ReadOnlySpan<DispatchChannel> channels)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string? prefix=null;
        foreach (var channel in channels)
            try
            {
                prefix??=@"Local\HarnessBridge-"+BridgeId.Key(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant())+"-";
                string name=prefix+channel;
                if (listen) return new EventWaitHandle(false,EventResetMode.AutoReset,name);
                if (EventWaitHandle.TryOpenExisting(name,out var signal))
                    using (signal) signal.Set();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        return null;
    }

    internal DispatchSignal(string root,DispatchChannel channel) =>
        pulse=ListenOrNotify(root,true,channel) ?? new EventWaitHandle(false,EventResetMode.AutoReset);

    private static readonly DispatchChannel[] All=Enum.GetValues<DispatchChannel>();
    internal static void BoardChanged(string root) => ListenOrNotify(root,false,All);
    internal static void QueueChanged(string root,string origin,bool completed=false) => ListenOrNotify(root,false,
        completed && origin=="antigravity" ? [DispatchChannel.ToCodex,DispatchChannel.Progress,DispatchChannel.Returns]
                                           : [ForOrigin(origin),DispatchChannel.Progress]);
    internal static void Notify(string root,DispatchChannel channel) => ListenOrNotify(root,false,channel);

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

    // Always read once, including on a zero timeout. Polling repairs missed cross-process wakes.
    internal static async Task<T> PollAsync<T>(TimeSpan timeout,int retryMs,CancellationToken ct,
        Func<(T Result,bool Pending)> read,Func<Task>? listen=null,DispatchSignal? pulse=null)
    {
        var start=Stopwatch.GetTimestamp();
        var interval=TimeSpan.FromMilliseconds(retryMs);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var signal=listen?.Invoke(); // Arm before the read so a commit cannot be missed before suspension.
            var (result,pending)=read();
            var left=pending ? timeout-Stopwatch.GetElapsedTime(start) : TimeSpan.Zero;
            if (left<=TimeSpan.Zero) return result;
            var delay=left<interval?left:interval;
            try { await (signal?.WaitAsync(delay,ct) ?? pulse?.WaitAsync(delay,ct) ?? Task.Delay(delay,ct)); }
            catch (TimeoutException) when (signal is not null) { }
        }
    }

    public void Dispose() => pulse.Dispose();
}

// Each in-flight delivery owns its ticket (or return chat) until it has finished.
// The durable claim runs only when we have a slot, and completion wakes the pump.
internal sealed class DispatchPump(string root,DispatchChannel channel,int capacity=4,int pollSeconds=2)
{
    private readonly DispatchSignal signal=new(root,channel);
    private readonly Dictionary<string,Task> active = new(StringComparer.Ordinal);
    internal bool HasRoom => active.Count < capacity;
    internal IReadOnlyCollection<string> Keys => active.Keys;

    internal void Track(string key,Task delivery) => active.Add(key,ObserveAsync(delivery));

    private async Task ObserveAsync(Task delivery)
    {
        try { await delivery; }
        finally { signal.Set(); }
    }

    internal async Task ProcessAsync(Action<DispatchPump> fill, CancellationToken stop)
    {
        using var listener=signal;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var (key,task) in active)
                {
                    if (!task.IsCompleted) continue;
                    await task;
                    active.Remove(key);
                }
                fill(this);
                await listener.WaitAsync(TimeSpan.FromSeconds(pollSeconds),stop);
            }
        }
        finally { await Task.WhenAll(active.Values); }
    }

    internal static async Task RunAsync(string root, string origin,
        Func<DispatchCatalog,WakeJob,CancellationToken,Task> deliver, CancellationToken stop, PiConnection? pi=null)
    {
        var catalog = new DispatchCatalog(root, origin: origin);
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
                pump.Track(job.Ticket,deliver(catalog,job,stop));
        }
        try { await new DispatchPump(root,DispatchSignal.ForOrigin(origin)).ProcessAsync(Fill,stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
