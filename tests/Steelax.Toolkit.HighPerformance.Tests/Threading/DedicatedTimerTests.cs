using Microsoft.Extensions.Time.Testing;
using Steelax.Toolkit.HighPerformance.Threading;

namespace Steelax.Toolkit.HighPerformance.Tests.Threading;

public sealed partial class DedicatedTimerTests
{
    private sealed class FakeScheduler
    {
        public readonly FakeTimeProvider Time = new();
        public readonly DedicatedTimerScheduler Scheduler;

        public FakeScheduler(uint coalesceWindow = 0)
            => Scheduler = new DedicatedTimerScheduler(Time, coalesceWindow);

        public void Advance(int ms) => Time.Advance(TimeSpan.FromMilliseconds(ms));
    }

    [Fact]
    public void OneShot_FiresAfterDueTime()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);

        fake.Advance(49);
        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);

        fake.Advance(1);
        Assert.Equal(1, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(1, fired);
    }

    [Fact]
    public void OneShot_WithState_PassesStateToCallback()
    {
        var fake = new FakeScheduler();
        var state = new object();

        object? received = null;
        fake.Scheduler.CreateTimer(s => received = s, state, TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan);

        fake.Advance(10);
        fake.Scheduler.ProcessDueTimers();

        Assert.Same(state, received);
    }

    [Fact]
    public void Periodic_FiresEveryPeriod_WhenAdvancedStepwise()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(25));

        for (int i = 0; i < 4; i++)
        {
            fake.Advance(25);
            fake.Scheduler.ProcessDueTimers();
        }

        Assert.Equal(4, fired);
    }

    [Fact]
    public void Periodic_DoesNotCatchUp_OnSingleLargeJump()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(25));

        fake.Advance(100);
        fake.Scheduler.ProcessDueTimers();

        Assert.Equal(1, fired);
    }

    [Fact]
    public void Change_ToLaterDueTime_ReschedulesWithoutFiringEarly()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        var timer = fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);

        fake.Advance(30);
        Assert.True(timer.Change(TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan));

        fake.Advance(20); // now = 50 (старый due)
        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);

        fake.Advance(80); // now = 130 (новый due)
        Assert.Equal(1, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Change_ToEarlierDueTime_FiresAtNewDeadline()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        var timer = fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);

        fake.Advance(50);
        Assert.True(timer.Change(TimeSpan.FromMilliseconds(20), Timeout.InfiniteTimeSpan)); // newDue = 70

        fake.Advance(20); // now = 70
        Assert.Equal(1, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Change_ToInfiniteTimeSpan_DeactivatesTimer()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        var timer = fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);

        Assert.True(timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));

        fake.Advance(100);
        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);

        // Повторная активация
        Assert.True(timer.Change(TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan));
        fake.Advance(10);
        Assert.Equal(1, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Dispose_PreventsCallback()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        var timer = fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
        timer.Dispose();

        fake.Advance(100);
        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);
    }

    [Fact]
    public void DisposeAsync_PreventsCallback()
    {
        var fake = new FakeScheduler();
        var fired = 0;

        var timer = fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
        timer.DisposeAsync();

        fake.Advance(100);
        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);
    }

    [Fact]
    public void Change_AfterDispose_ReturnsFalse()
    {
        var fake = new FakeScheduler();
        var timer = fake.Scheduler.CreateTimer(static _ => { }, null, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);

        timer.Dispose();

        Assert.False(timer.Change(TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public void MultipleTimers_FireInDeadlineOrder()
    {
        var fake = new FakeScheduler();
        var order = new List<int>();

        fake.Scheduler.CreateTimer(_ => order.Add(1), null, TimeSpan.FromMilliseconds(30), Timeout.InfiniteTimeSpan);
        fake.Scheduler.CreateTimer(_ => order.Add(2), null, TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan);
        fake.Scheduler.CreateTimer(_ => order.Add(3), null, TimeSpan.FromMilliseconds(20), Timeout.InfiniteTimeSpan);

        fake.Advance(30);
        fake.Scheduler.ProcessDueTimers();

        Assert.Equal(new[] { 2, 3, 1 }, order);
    }

    [Fact]
    public void CoalesceWindow_FiresTimerWithinWindowImmediately()
    {
        var fake = new FakeScheduler(15);
        var fired = 0;

        fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan);

        Assert.Equal(1, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(1, fired);
    }

    [Fact]
    public void CoalesceWindow_DoesNotFireTimerOutsideWindow()
    {
        var fake = new FakeScheduler(15);
        var fired = 0;

        fake.Scheduler.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);

        Assert.Equal(0, fake.Scheduler.ProcessDueTimers());
        Assert.Equal(0, fired);
    }

    [Fact]
    public void CreateTimer_WithNegativeDueTime_Throws()
    {
        var fake = new FakeScheduler();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            fake.Scheduler.CreateTimer(static _ => { }, null, TimeSpan.FromMilliseconds(-10), Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public async Task SharedProvider_FiresOnDedicatedThread()
    {
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var timer = DedicatedTimerProvider.Shared.CreateTimer(
            _ => fired.TrySetResult(),
            null,
            TimeSpan.FromMilliseconds(50),
            Timeout.InfiniteTimeSpan);

        await fired.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SharedProvider_Dispose_StopsFiring()
    {
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = DedicatedTimerProvider.Shared.CreateTimer(
            _ => fired.TrySetResult(),
            null,
            TimeSpan.FromMilliseconds(20),
            Timeout.InfiniteTimeSpan);

        timer.Dispose();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            fired.Task.WaitAsync(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));
    }
}
