using Steelax.Toolkit.HighPerformance.Threading;

namespace Steelax.Toolkit.HighPerformance.Tests.Threading;

public static partial class DedicatedTimerTests
{
    /// <summary>Интеграционные тесты на реальном выделенном потоке через <see cref="DedicatedTimerProvider.Shared"/>.</summary>
    [Collection(TestCollections.Sequential)]
    public sealed class Shared
    {
        [Fact]
        public async Task FiresOnDedicatedThread()
        {
            var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var timer = DedicatedTimerProvider.Shared.CreateTimer(
                _ => fired.TrySetResult(),
                null,
                TimeSpan.FromMilliseconds(50),
                Timeout.InfiniteTimeSpan);

            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Dispose_StopsFiring()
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
}
