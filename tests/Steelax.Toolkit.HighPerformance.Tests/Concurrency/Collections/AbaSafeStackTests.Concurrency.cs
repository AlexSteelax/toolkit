using Steelax.Toolkit.HighPerformance.Concurrency.Collections;

namespace Steelax.Toolkit.HighPerformance.Tests.Concurrency.Collections;

public static partial class AbaSafeStackTests
{
    public sealed class Concurrency
    {
        [Fact(Timeout = 10_000)]
        public void ConcurrentPushPop_NoItemLostOrDuplicated()
        {
            const int capacity = 64;
            const int threads = 8;
            const int iterations = 20_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var stack = new AbaSafeStack<Item>(capacity);
            var items = new Item[capacity];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = new Item(i);
                Assert.True(stack.TryPush(items[i], slotIndex: i));
            }

            var pops = 0L;
            var pushes = 0L;
            var nullPops = 0L;

            Parallel.For(0, threads, new ParallelOptions { CancellationToken = cts.Token }, _ =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    if (!stack.TryPop(out var item, out var slot))
                    {
                        Interlocked.Increment(ref nullPops);
                        continue;
                    }

                    Interlocked.Increment(ref pops);

                    // The slot must match its item (slot invariant)
                    if (!ReferenceEquals(item, items[slot]))
                    {
                        Assert.Fail($"Slot {slot} returned the wrong item");
                    }

                    if (!stack.TryPush(item, slot))
                    {
                        Assert.Fail("Push-back to the popped slot failed");
                    }

                    Interlocked.Increment(ref pushes);
                }
            });

            // Every pop must be pushed back — at most 8 items are held by threads and the capacity of 64
            // is enough, so the stack must never become empty (nullPop == 0 proves nothing was lost)
            Assert.Equal(0, nullPops);
            Assert.Equal(pops, pushes);

            var drained = 0L;
            var seen = new HashSet<Item>(ReferenceEqualityComparer.Instance);
            while (stack.TryPop(out var item, out var slot))
            {
                Assert.True(seen.Add(item), "Item appeared in the drain more than once");
                Assert.Same(items[slot], item);
                drained++;
            }

            Assert.Equal(capacity, drained);
            Assert.Equal(capacity, seen.Count);
        }

        [Fact(Timeout = 10_000)]
        public void ConcurrentPushPop_WithDroppedFallbackItems_KeepsPooledItemsIntact()
        {
            const int capacity = 32;
            const int threads = 8;
            const int iterations = 20_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var stack = new AbaSafeStack<Item>(capacity);
            var items = new Item[capacity];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = new Item(i);
                Assert.True(stack.TryPush(items[i], slotIndex: i));
            }

            Parallel.For(0, threads, new ParallelOptions { CancellationToken = cts.Token }, _ =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    if (!stack.TryPop(out var item, out var slot))
                    {
                        continue;
                    }

                    // Fallback items (slot out of range) must be dropped without touching the stack
                    Assert.False(stack.TryPush(new Item(-1), slotIndex: -1));
                    Assert.False(stack.TryPush(new Item(-2), slotIndex: capacity));

                    Assert.True(stack.TryPush(item, slot), "Push-back to the popped slot failed");
                }
            });

            var drained = 0L;
            var seen = new HashSet<Item>(ReferenceEqualityComparer.Instance);
            while (stack.TryPop(out var item, out var slot))
            {
                Assert.True(seen.Add(item), "Item appeared in the drain more than once");
                Assert.Same(items[slot], item);
                drained++;
            }

            Assert.Equal(capacity, drained);
            Assert.Equal(capacity, seen.Count);
        }
    }
}
