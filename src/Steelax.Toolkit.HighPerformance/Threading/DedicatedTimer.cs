using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Threading;

/// <summary>
/// A registered timer that lives in a <see cref="DedicatedTimerScheduler"/> heap.
/// Holds the timer state (due/period/disposed) and delegates lifecycle operations to the scheduler.
/// Mutations are lock-free from the caller's perspective (volatile reads / interlocked writes);
/// pending mutations are pushed onto an intrusive lock-free stack consumed by the scheduler thread.
/// </summary>
internal sealed class DedicatedTimer : ITimer
{
    private readonly DedicatedTimerScheduler _scheduler;
    private readonly TimerCallback _callback;
    private readonly object? _state;

    private long _dueTicks;
    private long _periodTicks;
    private int _disposed;

    // Intrusive lock-free "sync" stack node (thread-confined to the scheduler thread when drained).
    internal DedicatedTimer? NextPending;
    private int _isQueuedForSync;

    internal DedicatedTimer(DedicatedTimerScheduler scheduler, TimerCallback callback, object? state)
    {
        _scheduler = scheduler;
        _callback = callback;
        _state = state;
    }

    /// <summary>Whether the timer has been cancelled via <see cref="Dispose"/>.</summary>
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Absolute timestamp (in provider ticks) of the next due fire; <see cref="long.MaxValue"/> means inactive/paused.</summary>
    internal long DueTicks => Volatile.Read(ref _dueTicks);

    /// <summary>Recurring interval in provider ticks; 0 means one-shot (managed externally).</summary>
    internal long PeriodTicks => Volatile.Read(ref _periodTicks);

    /// <summary>Atomically replaces the due timestamp and returns the previous value.</summary>
    internal long ExchangeDue(long ticks) => Interlocked.Exchange(ref _dueTicks, ticks);

    /// <summary>Volatile-writes the recurring interval.</summary>
    internal void SetPeriod(long ticks) => Volatile.Write(ref _periodTicks, ticks);

    /// <summary>
    /// Reschedules the next fire only if the due timestamp has not been changed
    /// concurrently (e.g. by a user <see cref="Change"/>), preserving the user's value otherwise.
    /// </summary>
    internal void AdvanceNextDue(long expectedPrev, long nextDue) => Interlocked.CompareExchange(ref _dueTicks, nextDue, expectedPrev);

    /// <summary>Atomically marks the timer as disposed; returns a non-zero value if it was already disposed.</summary>
    internal int MarkDisposed() => Interlocked.Exchange(ref _disposed, 1);

    /// <summary>
    /// Claims the right to push this timer onto the sync stack exactly once.
    /// Returns false if it is already queued and will be picked up by the scheduler.
    /// </summary>
    internal bool TryMarkForSync() => Interlocked.Exchange(ref _isQueuedForSync, 1) == 0;

    /// <summary>Releases the sync-queue claim after the scheduler has consumed the node.</summary>
    internal void ClearSyncMark() => Volatile.Write(ref _isQueuedForSync, 0);

    /// <inheritdoc/>
    public bool Change(TimeSpan dueTime, TimeSpan period) => _scheduler.Change(this, dueTime, period);

    /// <inheritdoc/>
    public void Dispose() => _scheduler.Dispose(this);

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _scheduler.Dispose(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>Invokes the user callback from the scheduler loop thread. Exceptions propagate — fail-fast.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Invoke()
    {
        _callback.Invoke(_state);
    }
}
