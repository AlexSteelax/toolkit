using System.Collections.Concurrent;
using Steelax.Toolkit.HighPerformance.Threading;
// ReSharper disable AccessToDisposedClosure
// ReSharper disable AccessToModifiedClosure

namespace Steelax.Toolkit.HighPerformance.Tests.Threading;

public static partial class DedicatedTimerTests
{
    [Collection(TestCollections.Sequential)]
    public sealed class Concurrency
    {
        [Fact]
        public async Task ConcurrentChange_WhileProcessing_TimersKeepFiring()
        {
            var fake = new FakeScheduler();
            const int count = 32;
            var fired = new int[count];
            var timers = new DedicatedTimer[count];

            for (var i = 0; i < count; i++)
            {
                var index = i;
                timers[i] = fake.Scheduler.CreateTimer(
                    _ => Interlocked.Increment(ref fired[index]),
                    null,
                    TimeSpan.FromMilliseconds(1000),
                    Timeout.InfiniteTimeSpan);
            }

            using var cts = new CancellationTokenSource();
            var mutators = Enumerable.Range(0, 8)
                .Select(worker => Task.Run(() =>
                {
                    var rng = new Random(worker);
                    while (!cts.IsCancellationRequested)
                    {
                        var timer = timers[rng.Next(count)];
                        timer.Change(TimeSpan.FromMilliseconds(rng.Next(10, 200)), Timeout.InfiniteTimeSpan);
                    }
                }, TestContext.Current.CancellationToken))
                .ToArray();

            for (var step = 0; step < 200; step++)
            {
                fake.Advance(10);
                fake.Scheduler.ProcessDueTimers();
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }

            await cts.CancelAsync();
            await Task.WhenAll(mutators);

            fake.Advance(2000);
            fake.Scheduler.ProcessDueTimers();

            Assert.All(fired, f => Assert.True(f >= 1));
        }

        [Fact]
        public async Task ConcurrentDispose_WhileProcessing_NoTimerFiresTwice()
        {
            var fake = new FakeScheduler();
            const int count = 64;
            var fired = 0;
            var timers = new DedicatedTimer[count];

            for (var i = 0; i < count; i++)
            {
                timers[i] = fake.Scheduler.CreateTimer(
                    _ => Interlocked.Increment(ref fired),
                    null,
                    TimeSpan.FromMilliseconds(500),
                    Timeout.InfiniteTimeSpan);
            }

            using var cts = new CancellationTokenSource();
            var disposers = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() =>
                {
                    var rng = new Random(42);
                    while (!cts.IsCancellationRequested)
                        timers[rng.Next(count)].Dispose();
                }, TestContext.Current.CancellationToken))
                .ToArray();

            for (var step = 0; step < 200; step++)
            {
                fake.Advance(10);
                fake.Scheduler.ProcessDueTimers();
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }

            await cts.CancelAsync();
            await Task.WhenAll(disposers);

            fake.Advance(1000);
            fake.Scheduler.ProcessDueTimers();

            // one-shot таймеры не перепланируются, поэтому каждый может вызваться не более одного раза.
            Assert.InRange(fired, 0, count);
        }

        [Fact]
        public async Task ConcurrentCreateAndDispose_NoTimerSurvives()
        {
            var fake = new FakeScheduler();
            var fired = 0;

            var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < 50; i++)
                {
                    var timer = fake.Scheduler.CreateTimer(
                        _ => Interlocked.Increment(ref fired),
                        null,
                        TimeSpan.FromMilliseconds(100),
                        Timeout.InfiniteTimeSpan);
                    timer.Dispose();
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            fake.Advance(1000);
            fake.Scheduler.ProcessDueTimers();

            Assert.Equal(0, fired);
        }

        [Fact]
        public void Dispose_FromWithinCallback_IsSafe()
        {
            var fired = 0;
            ITimer? timer = null;

            timer = DedicatedTimerProvider.Shared.CreateTimer(
                _ =>
                {
                    Interlocked.Increment(ref fired);
                    timer?.Dispose();
                },
                null,
                TimeSpan.FromMilliseconds(50),
                Timeout.InfiniteTimeSpan);

            Assert.True(SpinWait.SpinUntil(
                () => Volatile.Read(ref fired) > 0,
                TimeSpan.FromSeconds(5)));

            Assert.Equal(1, Volatile.Read(ref fired));
        }

        [Fact]
        public void Change_FromWithinCallback_ReschedulesPeriodicTimer()
        {
            var fired = 0;
            ITimer? timer = null;

            timer = DedicatedTimerProvider.Shared.CreateTimer(
                _ =>
                {
                    // The first tick may race with assignment of the timer variable, so null is safe to skip.
                    if (Interlocked.Increment(ref fired) == 1)
                        timer?.Change(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(20));
                },
                null,
                TimeSpan.FromMilliseconds(50),
                TimeSpan.FromMilliseconds(50));

            Assert.True(SpinWait.SpinUntil(
                () => Volatile.Read(ref fired) >= 3,
                TimeSpan.FromSeconds(5)));

            timer.Dispose();

            Assert.True(Volatile.Read(ref fired) >= 3);
        }

        [Fact]
        public async Task ConcurrentReschedule_OnSharedProvider_NoCrash()
        {
            var exceptions = new ConcurrentQueue<Exception>();
            var fired = 0;

            var timer = DedicatedTimerProvider.Shared.CreateTimer(
                _ => Interlocked.Increment(ref fired),
                null,
                TimeSpan.FromMilliseconds(5),
                TimeSpan.FromMilliseconds(10));

            var mutators = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            {
                var rng = new Random(worker);
                try
                {
                    for (var i = 0; i < 200; i++)
                        timer.Change(
                            TimeSpan.FromMilliseconds(rng.Next(1, 20)),
                            TimeSpan.FromMilliseconds(rng.Next(5, 25)));
                }
                catch (Exception ex)
                {
                    exceptions.Enqueue(ex);
                }
            }, TestContext.Current.CancellationToken)).ToArray();

            await Task.WhenAll(mutators);

            Assert.True(SpinWait.SpinUntil(
                () => Volatile.Read(ref fired) > 0,
                TimeSpan.FromSeconds(5)));

            timer.Dispose();

            Assert.True(exceptions.IsEmpty);
            Assert.True(Volatile.Read(ref fired) > 0);
        }
    }
}
