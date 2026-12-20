using Steelax.Toolkit.HighPerformance.Concurrency.Primitives;

namespace Steelax.Toolkit.HighPerformance.Tests.Concurrency.Primitives;

public static partial class BitTaskAnyTests
{
    public sealed class ClearAllReady
    {
        [Fact]
        public void WhenNoneReady_ReturnsZero_AndStateUnchanged()
        {
            var set = new BitTaskAny(() => { }, 3);

            Assert.Equal(0, set.ClearAllReady());
            Assert.Equal(0, set.Count);
            Assert.Equal(0, set.CountReady);
            Assert.False(set.HasReady);
            Assert.True(set.CanAdd);
        }

        [Fact]
        public async Task SingleCompletedTask_IsCleared_AndSlotFreed()
        {
            var signal = new TaskCompletionSource();
            var set = new BitTaskAny(() => signal.TrySetResult(), 2);
            var tcs = new TaskCompletionSource();

            set.Insert(tcs.Task);
            tcs.SetResult();
            await signal.Task;

            Assert.Equal(1, set.ClearAllReady());
            Assert.Equal(0, set.Count);
            Assert.Equal(0, set.CountReady);
            Assert.False(set.HasReady);
            Assert.True(set.CanAdd);
        }

        [Fact]
        public async Task MultipleReady_ReturnsCount_AndFreesAllSlots()
        {
            var signal = new TaskCompletionSource();
            var set = new BitTaskAny(() => signal.TrySetResult(), 4);
            var tcs1 = new TaskCompletionSource();
            var tcs2 = new TaskCompletionSource();
            var tcs3 = new TaskCompletionSource();

            set.Insert(tcs1.Task);
            set.Insert(tcs2.Task);
            set.Insert(tcs3.Task);
            tcs1.SetResult();
            tcs2.SetResult();
            tcs3.SetResult();
            await signal.Task;

            Assert.Equal(3, set.ClearAllReady());
            Assert.Equal(0, set.Count);
            Assert.Equal(0, set.CountReady);
            Assert.False(set.HasReady);
            Assert.True(set.CanAdd);
        }

        [Fact]
        public async Task OnlyReadyTasks_AreCleared_PendingRemainOccupied()
        {
            var signal = new TaskCompletionSource();
            var set = new BitTaskAny(() => signal.TrySetResult(), 4);
            var completed = new TaskCompletionSource();
            var pending1 = new TaskCompletionSource();
            var pending2 = new TaskCompletionSource();

            set.Insert(completed.Task);
            set.Insert(pending1.Task);
            set.Insert(pending2.Task);
            completed.SetResult();
            await signal.Task;

            Assert.Equal(1, set.ClearAllReady());
            Assert.Equal(2, set.Count);
            Assert.Equal(0, set.CountReady);
            Assert.False(set.HasReady);
            Assert.True(set.CanAdd);
        }

        [Fact]
        public void ReadySlots_AreReusableAfterClear()
        {
            var set = new BitTaskAny(() => { }, 2);

            set.Insert(Task.CompletedTask);
            set.Insert(Task.CompletedTask);

            Assert.Equal(2, set.ClearAllReady());
            Assert.True(set.CanAdd);

            var reused = set.Insert(Task.CompletedTask);
            Assert.True(reused >= 0);
            Assert.Equal(1, set.Count);
        }

        [Fact]
        public async Task TaskCompletingAfterClear_SignalsAndIsTracked()
        {
            var signalCount = 0;
            var set = new BitTaskAny(() => signalCount++, 2);
            var completed = new TaskCompletionSource();
            var late = new TaskCompletionSource();

            set.Insert(completed.Task);
            set.Insert(late.Task);
            completed.SetResult();

            Assert.Equal(1, set.ClearAllReady());

            late.SetResult();
            Assert.Equal(2, signalCount);
            Assert.True(set.HasReady);
            Assert.Equal(1, set.CountReady);
            Assert.Equal(1, set.Count);
        }

        [Fact(Timeout = 5000)]
        public async Task ConcurrentCompletions_DrainUntilEmpty_NotLost()
        {
            var set = new BitTaskAny(() => { }, 32);
            var tcss = Enumerable.Range(0, 32).Select(_ => new TaskCompletionSource()).ToArray();

            foreach (var tcs in tcss)
                set.Insert(tcs.Task);

            await Task.WhenAll(tcss.Select(tcs => Task.Run(tcs.SetResult, TestContext.Current.CancellationToken))).WaitAsync(TestContext.Current.CancellationToken);

            var total = 0;
            while (set.HasReady)
                total += set.ClearAllReady();

            Assert.Equal(32, total);
            Assert.Equal(0, set.Count);
            Assert.False(set.HasReady);
            Assert.True(set.CanAdd);
        }
    }
}
