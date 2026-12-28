namespace RustyLlama;

/// <summary>One owned FIFO across managed jobs. Pausing revokes queued work and cancels the active lease;
/// the pause never completes until the active owner has actually finished its cleanup.</summary>
public sealed class ManagedJobQueue
{
    private readonly object sync = new();
    private readonly LinkedList<Waiter> waiters = new();
    private Lease? active;
    private int pauses;
    private bool restartRequired;
    public bool RestartRequired { get { lock(sync) return restartRequired; } }
    private TaskCompletionSource? drained;
    public event Action? Changed;
    public (string? Active, int Queued, bool Paused) Snapshot
    { get { lock (sync) return (active?.Kind, waiters.Count, pauses > 0); } }
    private void Notify() { try { Changed?.Invoke(); } catch { /* Display callbacks must not corrupt ownership. */ } }
    private sealed class Waiter(string kind, CancellationToken token, CancellationToken waitToken)
    {
        public string Kind = kind;
        public CancellationToken Token = token;
        public CancellationToken WaitToken = waitToken;
        public readonly TaskCompletionSource<Lease> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node;
    }
    public sealed class Lease : IDisposable
    {
        private ManagedJobQueue? owner;
        private readonly CancellationTokenSource source;
        public string Kind { get; }
        public CancellationToken Token => source.Token;
        internal Lease(ManagedJobQueue queue, string kind, CancellationToken token)
        { owner = queue; Kind = kind; source = CancellationTokenSource.CreateLinkedTokenSource(token); source.CancelAfter(TimeSpan.FromMinutes(15)); }
        internal void Cancel() { _ = CancelCallbacksAsync(); }
        private async Task CancelCallbacksAsync()
        { try { await source.CancelAsync().ConfigureAwait(false); } catch { /* A callback cannot revoke queue ownership. */ } }
        public void Dispose()
        {
            var queue = Interlocked.Exchange(ref owner, null);
            if (queue is null) return;
            queue.Release(this);
            source.Dispose();
        }
    }
    public async Task<Lease> EnterAsync(string kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token); wait.CancelAfter(TimeSpan.FromMinutes(15));
        Waiter w;
        lock (sync)
        {
            if (pauses > 0) throw new InvalidOperationException("Managed jobs are paused.");
            if (active is null && waiters.Count == 0)
            {
                w = new(kind, token, wait.Token);
                active = new Lease(this, kind, token);
                w.Completion.SetResult(active);
            }
            else
            {
                if (waiters.Count >= 16) throw new InvalidOperationException("Managed job queue is full.");
                w = new(kind, token, wait.Token); w.Node = waiters.AddLast(w);
            }
        }
        Notify();
        using var registration = wait.Token.Register(() => {
            lock (sync)
            {
                if (w.Node?.List is null) return;
                waiters.Remove(w.Node); w.Node = null; w.Completion.TrySetCanceled(wait.Token);
            }
            Notify();
        });
        return await w.Completion.Task.ConfigureAwait(false);
    }
    public Lease? TryEnter(string kind)
    {
        Lease lease;
        lock (sync)
        {
            if (active is not null || waiters.Count != 0 || pauses > 0) return null;
            active = lease = new Lease(this, kind, CancellationToken.None);
        }
        Notify();
        return lease;
    }
    private void Release(Lease lease)
    {
        lock (sync)
        {
            if (!ReferenceEquals(active, lease)) return;
            active = null;
            if (pauses > 0) { drained?.TrySetResult(); drained = null; }
            else while (waiters.First is { } node)
            {
                var w = node.Value; waiters.RemoveFirst(); w.Node = null;
                if (w.WaitToken.IsCancellationRequested) { w.Completion.TrySetCanceled(w.WaitToken); continue; }
                active = new Lease(this, w.Kind, w.Token);
                w.Completion.SetResult(active); break;
            }
        }
        Notify();
    }
    /// <summary>Unknown owned-process termination permanently blocks admission without transferring its lease.</summary>
    internal void BlockUntilRestart()
    {
        lock(sync)
        {
            if(restartRequired)return;
            restartRequired=true;pauses++;
            while(waiters.First is { } node)
            {
                waiters.RemoveFirst();node.Value.Node=null;
                node.Value.Completion.TrySetException(new InvalidOperationException("Managed runtime cleanup is unverified; restart required."));
            }
        }
        Notify();
    }
    public async Task<IDisposable> PauseAsync()
    {
        Task untilIdle;
        Lease? cancel;
        lock (sync)
        {
            pauses++;
            while (waiters.First is { } node)
            {
                waiters.RemoveFirst(); node.Value.Node = null;
                node.Value.Completion.TrySetException(new InvalidOperationException("Managed jobs stopped; no automatic replay."));
            }
            cancel = active;
            untilIdle = cancel is null ? Task.CompletedTask : (drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        cancel?.Cancel(); Notify();
        try { await untilIdle.WaitAsync(TimeSpan.FromSeconds(45)).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // Never decrement this pause on failure; permanently fail closed until restart.
            // The still-owned lease is not released or transferred by this timeout.
            lock(sync) restartRequired = true; Notify();
            throw new InvalidOperationException("Managed job cleanup did not finish. Further jobs blocked; exit and inspect the runtime.");
        }
        return new Pause(this);
    }
    private sealed class Pause(ManagedJobQueue queue) : IDisposable
    {
        private ManagedJobQueue? owner = queue;
        public void Dispose()
        {
            var q = Interlocked.Exchange(ref owner, null);
            if (q is null) return;
            lock (q.sync) q.pauses--;
            q.Notify();
        }
    }
}
