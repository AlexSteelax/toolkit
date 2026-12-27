using System.Runtime.CompilerServices;
using Celerity.Collections;
using Celerity.Hashing;

namespace Steelax.Toolkit.HighPerformance.Threading;

/// <summary>
/// A single-threaded timer scheduler: a dedicated background thread drives an
/// <see cref="IndexedPriorityQueue{TElement,TPriority,THasher}"/> of <see cref="DedicatedTimer"/>s,
/// sleeping with <see cref="Monitor.Wait(object)"/> until the earliest deadline (or a pulse)
/// and firing all due timers in one batched pass. Timer mutations stay lock-free on the caller side;
/// the scheduler lock is only taken for heap operations.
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

    private readonly IndexedPriorityQueue<DedicatedTimer, long, TimerHasher> _queue = new();
    private readonly List<DedicatedTimer> _due = [];
    private readonly object _lock = new();

    private Thread? _thread;

    /// <summary>Timestamp at which the loop thread is scheduled to wake up (by timeout), in provider ticks.</summary>
    private long _wakeUpAtTicks;

    /// <summary>Starts the background loop thread (idempotent guard is the caller's responsibility).</summary>
    internal void EnsureStart()
    {
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = nameof(DedicatedTimerScheduler)
        };

        _thread.Start();
    }

    /// <summary>
    /// Creates a timer and registers it in the heap. The due timestamp is computed from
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

        Register(timer, dueTicks);

        return timer;
    }

    /// <summary>Inserts the timer into the heap and wakes the loop if the new deadline is earlier than its current wake-up.</summary>
    internal void Register(DedicatedTimer timer, long dueTicks)
    {
        lock (_lock)
        {
            _queue.Enqueue(timer, dueTicks);
            PulseIfEarlierThanWakeUp(dueTicks);
        }
    }

    /// <summary>Recomputes the timer schedule and reprioritizes it when the deadline is shortened.</summary>
    /// <returns>False if the timer has already been disposed.</returns>
    public bool Change(DedicatedTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        if (timer.IsDisposed)
            return false;

        var now = timeProvider.GetTimestamp();
        var (newDue, newPeriod) = ParseSchedule(dueTime, period, now);

        timer.SetPeriod(newPeriod);
        var prevDue = timer.ExchangeDue(newDue);

        // Only shortening requires a reprioritization: postponing is lazily corrected on the next pop.
        if (newDue < prevDue)
            OnTimerShortened(timer);

        return true;
    }

    /// <summary>
    /// Cancels the timer immediately: marks it disposed and removes it from the heap under the lock.
    /// A callback already dequeued by the loop may still run once (standard timer race).
    /// </summary>
    public void Dispose(DedicatedTimer timer)
    {
        if (timer.MarkDisposed() != 0)
            return;

        lock (_lock)
            _queue.Remove(timer, out _);
    }

    /// <summary>Moves a shortened timer to its new priority in the heap and wakes the loop if needed.</summary>
    internal void OnTimerShortened(DedicatedTimer timer)
    {
        lock (_lock)
        {
            if (timer.IsDisposed)
                return;

            var actualDue = timer.DueTicks;
            if (_queue.Contains(timer))
                _queue.Update(timer, actualDue);
            else
                _queue.Enqueue(timer, actualDue);

            PulseIfEarlierThanWakeUp(actualDue);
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
    /// Fires every timer whose deadline has arrived (within the coalescing window) in a single pass.
    /// Returns the number of invoked callbacks. Callbacks run outside the lock.
    /// Designed to be called from a single thread (the loop thread or a test driver).
    /// </summary>
    internal int ProcessDueTimers()
    {
        _due.Clear();

        lock (_lock)
        {
            var now = timeProvider.GetTimestamp();

            while (_queue.TryPeek(out var next, out var queueDue) &&
                   queueDue != long.MaxValue &&
                   queueDue <= now + _coalesceTicks)
            {
                _queue.Dequeue();

                if (next.IsDisposed)
                    continue;

                // The heap priority may be stale (a concurrent Change postponed the timer):
                // re-check the actual due and reinsert it without firing.
                var actualDue = next.DueTicks;
                if (actualDue > now + _coalesceTicks)
                {
                    _queue.Enqueue(next, actualDue);
                    continue;
                }

                var period = next.PeriodTicks;
                if (period > 0)
                {
                    // Schedule the next fire relative to the actual due (no drift); if behind, jump forward.
                    var nextDue = actualDue + period;
                    if (nextDue <= now)
                        nextDue = now + period;

                    next.AdvanceNextDue(actualDue, nextDue);
                    _queue.Enqueue(next, next.DueTicks);
                }

                _due.Add(next);
            }
        }

        foreach (var timer in _due)
            timer.Invoke();

        return _due.Count;
    }

    /// <summary>Wakes the loop thread only if the given deadline is meaningfully earlier than its scheduled wake-up.</summary>
    private void PulseIfEarlierThanWakeUp(long dueTicks)
    {
        var wakeUpAt = Volatile.Read(ref _wakeUpAtTicks);
        if (wakeUpAt > 0 && dueTicks < wakeUpAt - _coalesceTicks)
            Monitor.Pulse(_lock);
    }

    /// <summary>
    /// The scheduler loop: decides whether to sleep until the earliest deadline (or until a pulse)
    /// and otherwise delegates firing to <see cref="ProcessDueTimers"/>.
    /// </summary>
    private void Loop()
    {
        while (true)
        {
            lock (_lock)
            {
                // Reset the scheduled wake-up: any registration decision is re-evaluated below.
                Volatile.Write(ref _wakeUpAtTicks, 0);

                // Empty queue or everything inactive: sleep indefinitely until a pulse.
                if (!_queue.TryPeek(out _, out var queueDue) || queueDue == long.MaxValue)
                {
                    Volatile.Write(ref _wakeUpAtTicks, long.MaxValue);
                    Monitor.Wait(_lock);
                    continue;
                }

                var now = timeProvider.GetTimestamp();
                if (queueDue > now + _coalesceTicks)
                {
                    // Sleep until the earliest deadline (rounded up), unless a pulse wakes us earlier.
                    var remainingTicks = queueDue - now;
                    var waitMs = Math.Max(1,
                        (int)((remainingTicks * 1000 + timeProvider.TimestampFrequency - 1) / timeProvider.TimestampFrequency));

                    Volatile.Write(ref _wakeUpAtTicks, now + MsToTicks(waitMs, timeProvider.TimestampFrequency));
                    Monitor.Wait(_lock, waitMs);
                    continue;
                }
            }

            ProcessDueTimers();
        }
    }

    private static long MsToTicks(long ms, long frequency) => ms * frequency / 1000;

    /// <summary>Reference-equality hash provider required by the heap keyed on <see cref="DedicatedTimer"/> instances.</summary>
    private readonly struct TimerHasher : IHashProvider<DedicatedTimer>
    {
        public int Hash(DedicatedTimer key) => RuntimeHelpers.GetHashCode(key);
    }
}
