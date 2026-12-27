using System.Runtime.CompilerServices;
using Celerity.Collections;
using Celerity.Hashing;

namespace Steelax.Toolkit.HighPerformance.Threading;

/// <summary>
/// A single-threaded timer scheduler: a dedicated background thread owns an
/// <see cref="IndexedPriorityQueue{TElement,TPriority,THasher}"/> of <see cref="DedicatedTimer"/>s.
/// All external mutations (create, shorten, dispose) are lock-free on the caller side: they push the
/// timer onto an intrusive lock-free stack and optionally signal a <see cref="ManualResetEventSlim"/>.
/// The loop thread drains the stack, owns the heap exclusively, sleeps until the earliest deadline
/// (or a signal) and fires due timers one at a time.
/// </summary>
internal sealed class DedicatedTimerScheduler(TimeProvider timeProvider, uint coalesceWindow)
{
    private const uint MaxSupportedTimeout = uint.MaxValue - 1;

    /// <summary>
    /// The process-wide scheduler backed by <see cref="TimeProvider.System"/>.
    /// Lazily created; the background thread is started on first access.
    /// </summary>
    public static DedicatedTimerScheduler Instance
    {
        get
        {
            if (field is not null)
                return field;

            field = new DedicatedTimerScheduler(TimeProvider.System, 15);
            field.EnsureStart();

            return field;
        }
    }

    /// <summary>Coalescing window in provider ticks: timers within it are treated as due.</summary>
    private readonly long _coalesceTicks = MsToTicks(coalesceWindow, timeProvider.TimestampFrequency);

    /// <summary>The heap; exclusively owned by the scheduler thread (or a single test driver).</summary>
    private readonly IndexedPriorityQueue<DedicatedTimer, long, TimerHasher> _queue = new();
    private readonly ManualResetEventSlim _wakeup = new(false);
    // ReSharper disable once NotAccessedField.Local
    private Thread? _thread;

    /// <summary>Head of the intrusive lock-free stack of pending mutations.</summary>
    private DedicatedTimer? _pendingHead;

    /// <summary>Timestamp at which the loop thread is scheduled to wake up (by timeout), in provider ticks.</summary>
    private long _wakeUpAtTicks;

    /// <summary>Starts the background loop thread.</summary>
    private void EnsureStart()
    {
        var thread = new Thread(Loop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = nameof(DedicatedTimerScheduler)
        };

        _thread = thread;
        thread.Start();
    }

    /// <summary>
    /// Creates a timer and queues it for registration. The due timestamp is computed from
    /// <paramref name="dueTime"/> and the current provider time; <paramref name="period"/> of
    /// <see cref="Timeout.InfiniteTimeSpan"/> (or zero) makes the timer one-shot.
    /// </summary>
    internal DedicatedTimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new DedicatedTimer(this, callback, state);

        var now = timeProvider.GetTimestamp();
        var (dueTicks, periodTicks) = ParseSchedule(dueTime, period, now);

        timer.SetPeriod(periodTicks);
        timer.ExchangeDue(dueTicks);

        EnqueueSync(timer, dueTicks);

        return timer;
    }

    /// <summary>Recomputes the timer schedule and queues a reprioritization when the deadline is shortened.</summary>
    /// <returns>False if the timer has already been disposed.</returns>
    public bool Change(DedicatedTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        if (timer.IsDisposed)
            return false;

        var now = timeProvider.GetTimestamp();
        var (newDue, newPeriod) = ParseSchedule(dueTime, period, now);

        timer.SetPeriod(newPeriod);
        var prevDue = timer.ExchangeDue(newDue);

        // Postponing (newDue >= prevDue) needs no synchronization: the loop lazily corrects
        // the stale heap priority on its next pass. Only shortening requires a reprioritization.
        if (newDue < prevDue)
            EnqueueSync(timer, newDue);

        return true;
    }

    /// <summary>
    /// Cancels the timer: marks it disposed and queues it for removal from the heap.
    /// A callback already dequeued by the loop may still run once (standard timer race).
    /// </summary>
    public void Dispose(DedicatedTimer timer)
    {
        if (timer.MarkDisposed() != 0)
            return;

        EnqueueSync(timer, long.MaxValue);
    }

    /// <summary>
    /// Lock-free push of a pending mutation onto the intrusive stack; wakes the loop thread only
    /// if the target deadline is meaningfully earlier than its scheduled wake-up.
    /// </summary>
    private void EnqueueSync(DedicatedTimer timer, long targetDueTicks)
    {
        if (timer.TryMarkForSync())
        {
            DedicatedTimer? head;
            do
            {
                head = Volatile.Read(ref _pendingHead);
                timer.NextPending = head;
            }
            while (Interlocked.CompareExchange(ref _pendingHead, timer, head) != head);
        }

        var wakeUpAt = Volatile.Read(ref _wakeUpAtTicks);
        if (wakeUpAt > 0 && targetDueTicks < wakeUpAt - _coalesceTicks)
            _wakeup.Set();
    }

    /// <summary>
    /// Applies all queued mutations to the heap on the scheduler thread. The sync mark is cleared
    /// before reading the timer state so that a concurrent <see cref="Change"/> either lands on the
    /// stack or is observed by this read — never lost.
    /// </summary>
    private void DrainPending()
    {
        var current = Interlocked.Exchange(ref _pendingHead, null);
        while (current is not null)
        {
            var next = current.NextPending;
            current.NextPending = null;
            current.ClearSyncMark();

            if (current.IsDisposed)
                _queue.Remove(current, out _);
            else
                _queue.EnqueueOrUpdate(current, current.DueTicks);

            current = next;
        }
    }

    /// <summary>
    /// Validates the BCL timer contract (non-negative values or <see cref="Timeout.InfiniteTimeSpan"/>)
    /// and converts the schedule into provider ticks. A negative due time means "inactive".
    /// </summary>
    private (long DueTicks, long PeriodTicks) ParseSchedule(TimeSpan dueTime, TimeSpan period, long now)
    {
        var dueMs = (long)dueTime.TotalMilliseconds;
        ArgumentOutOfRangeException.ThrowIfLessThan(dueMs, -1, nameof(dueTime));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dueMs, MaxSupportedTimeout, nameof(dueTime));

        var periodMs = (long)period.TotalMilliseconds;
        ArgumentOutOfRangeException.ThrowIfLessThan(periodMs, -1, nameof(period));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(periodMs, MaxSupportedTimeout, nameof(period));

        var dueTicks = dueMs < 0 ? long.MaxValue : now + MsToTicks(dueMs, timeProvider.TimestampFrequency);
        var periodTicks = periodMs <= 0 ? 0 : MsToTicks(periodMs, timeProvider.TimestampFrequency); // -1 (Infinite) or 0 -> one-shot

        return (dueTicks, periodTicks);
    }

    /// <summary>
    /// Fires all timers whose deadline has arrived, one at a time. Returns the number of invocations.
    /// Designed to be called from a single thread (the loop thread or a test driver).
    /// </summary>
    internal int ProcessDueTimers()
    {
        DrainPending();

        var count = 0;
        while (TryFireOne())
            count++;

        return count;
    }

    /// <summary>
    /// A single processing step: drains pending mutations and fires at most one due timer.
    /// Returns true if any work was done (fire, reposition or removal). No waiting.
    /// </summary>
    internal bool TryProcessNext()
    {
        DrainPending();
        return TryFireOne();
    }

    /// <summary>
    /// Fires one due timer, or lazily corrects the heap priority of a postponed/disposed timer.
    /// A fired one-shot timer is "paused": it stays in the heap at <see cref="long.MaxValue"/>
    /// until an external <see cref="Change"/> reactivates it. Priorities are updated in place
    /// (<see cref="IndexedPriorityQueue{TElement,TPriority,THasher}.Update"/>) rather than by
    /// dequeue/re-enqueue.
    /// </summary>
    private bool TryFireOne()
    {
        if (_queue.Count == 0 || !_queue.TryPeek(out var next, out var queueDue) || queueDue == long.MaxValue)
            return false;

        var now = timeProvider.GetTimestamp();
        if (queueDue > now + _coalesceTicks)
            return false;

        if (next.IsDisposed)
        {
            _queue.Remove(next, out _); // drop stale entry
            return true;
        }

        // The heap priority may be stale (a concurrent Change postponed the timer):
        // re-check the actual due and reposition it without firing.
        var actualDue = next.DueTicks;
        if (actualDue > now + _coalesceTicks)
        {
            _queue.Update(next, actualDue);
            return true; // repositioned
        }

        var period = next.PeriodTicks;
        if (period > 0)
        {
            // Schedule the next fire relative to the actual due (no drift); if behind, jump forward.
            var nextDue = actualDue + period;
            if (nextDue <= now)
                nextDue = now + period;

            next.AdvanceNextDue(actualDue, nextDue);
        }
        else
        {
            // One-shot: becomes paused rather than removed, so an external Change can reactivate it.
            next.AdvanceNextDue(actualDue, long.MaxValue);
        }

        _queue.Update(next, next.DueTicks);

        next.Invoke();
        return true;
    }

    /// <summary>
    /// The scheduler loop: drains pending mutations, fires everything currently due, then sleeps
    /// until the earliest deadline (or a signal) unless new mutations arrived meanwhile.
    /// </summary>
    private void Loop()
    {
        while (true)
        {
            _wakeup.Reset();
            Volatile.Write(ref _wakeUpAtTicks, 0);

            DrainPending();

            while (TryFireOne()) { }

            if (_queue.Count == 0 || !_queue.TryPeek(out _, out var queueDue) || queueDue == long.MaxValue)
            {
                Volatile.Write(ref _wakeUpAtTicks, long.MaxValue);
                if (Volatile.Read(ref _pendingHead) is null)
                    _wakeup.Wait();
                continue;
            }

            var now = timeProvider.GetTimestamp();
            if (queueDue > now + _coalesceTicks)
            {
                // Sleep until the earliest deadline (rounded up), unless a signal wakes us earlier.
                var remainingTicks = queueDue - now;
                var waitMs = Math.Max(1,
                    (int)((remainingTicks * 1000 + timeProvider.TimestampFrequency - 1) / timeProvider.TimestampFrequency));

                Volatile.Write(ref _wakeUpAtTicks, now + MsToTicks(waitMs, timeProvider.TimestampFrequency));
                if (Volatile.Read(ref _pendingHead) is null)
                    _wakeup.Wait(waitMs);
            }
        }
        // ReSharper disable once FunctionNeverReturns
    }

    private static long MsToTicks(long ms, long frequency) => ms * frequency / 1000;

    /// <summary>Reference-equality hash provider required by the heap keyed on <see cref="DedicatedTimer"/> instances.</summary>
    private readonly struct TimerHasher : IHashProvider<DedicatedTimer>
    {
        public int Hash(DedicatedTimer key) => RuntimeHelpers.GetHashCode(key);
    }
}
