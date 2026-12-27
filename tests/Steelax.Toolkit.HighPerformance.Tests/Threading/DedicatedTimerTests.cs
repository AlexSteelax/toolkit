using Microsoft.Extensions.Time.Testing;
using Steelax.Toolkit.HighPerformance.Threading;

namespace Steelax.Toolkit.HighPerformance.Tests.Threading;

public static partial class DedicatedTimerTests
{
    private sealed class FakeScheduler
    {
        public readonly FakeTimeProvider Time = new();
        public readonly DedicatedTimerScheduler Scheduler;

        public FakeScheduler(uint coalesceWindow = 0)
            => Scheduler = new DedicatedTimerScheduler(Time, coalesceWindow);

        public void Advance(int ms) => Time.Advance(TimeSpan.FromMilliseconds(ms));
    }
}
