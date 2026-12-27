namespace Steelax.Toolkit.HighPerformance.Threading;

/// <summary>
/// A <see cref="TimeProvider"/> whose timers run on a dedicated background scheduler thread
/// instead of the <see cref="ThreadPool"/>. Callbacks never contend with pooled work and stay
/// isolated from <see cref="ThreadPool"/> starvation.
/// </summary>
public sealed class DedicatedTimerProvider : TimeProvider
{
    /// <summary>A process-wide provider backed by <see cref="DedicatedTimerScheduler.Instance"/>.</summary>
    public static DedicatedTimerProvider Shared { get; } = new();

    /// <inheritdoc/>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return DedicatedTimerScheduler.Instance.CreateTimer(callback, state, dueTime, period);
    }
}
