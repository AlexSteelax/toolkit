using System.Collections.Concurrent;
using Steelax.Toolkit.HighPerformance.Buffers;

namespace Steelax.Toolkit.HighPerformance.Tests.Buffers;

public static partial class MemoryOwnerPoolTests
{
    public sealed class Concurrency
    {
        [FlakyFact(10, Timeout = 30_000)]
        public void ConcurrentRentReturn_DataIntegrity()
        {
            const int capacity = 64;
            const int threads = 8;
            const int iterations = 10_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var pool = new MemoryOwnerPool<int>(capacity);

            Parallel.For(0, threads, new ParallelOptions { CancellationToken = cts.Token }, t =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    using var owner = pool.Allocate(64);
                    var span = owner.Span;

                    for (var j = 0; j < span.Length; j++)
                    {
                        span[j] = t;
                    }

                    for (var j = 0; j < span.Length; j++)
                    {
                        if (span[j] != t)
                        {
                            Assert.Fail($"Thread {t}: segment corrupted at {j}");
                        }
                    }
                }
            });
        }

        [FlakyFact(10, Timeout = 30_000)]
        public void ConcurrentRentReturn_WithFallbackPath_NoCorruption()
        {
            // Budget cap is smaller than the thread count — the peak holds wrappers beyond the budget (fallback -> GC)
            const int capacity = 4;
            const int threads = 16;
            const int iterations = 5_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var pool = new MemoryOwnerPool<int>(capacity);

            Parallel.For(0, threads, new ParallelOptions { CancellationToken = cts.Token }, t =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    using var owner = pool.Allocate(32);
                    var span = owner.Span;

                    for (var j = 0; j < span.Length; j++)
                    {
                        span[j] = t;
                    }

                    if (span[span.Length - 1] != t)
                    {
                        Assert.Fail($"Thread {t}: segment corrupted");
                    }
                }
            });
        }

        [FlakyFact(10, Timeout = 30_000)]
        public async Task ConcurrentProducerConsumer_CirculatesWrappersWithoutLoss()
        {
            const int capacity = 128;
            const int count = 20_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var pool = new MemoryOwnerPool<int>(capacity);
            var handoff = new ConcurrentQueue<(MemoryOwnerPool<int>.MemoryOwner Owner, int Expected)>();
            var consumerSeen = 0L;

            var producer = Task.Run(() =>
            {
                for (var i = 0; i < count; i++)
                {
                    var owner = pool.Allocate(32);
                    owner.Span.Fill(i);
                    handoff.Enqueue((owner, i));
                }
            }, cts.Token);

            var consumer = Task.Run(() =>
            {
                while (Volatile.Read(ref consumerSeen) < count)
                {
                    if (handoff.TryDequeue(out var item))
                    {
                        foreach (var value in item.Owner)
                        {
                            Assert.Equal(item.Expected, value);
                        }

                        item.Owner.Dispose();
                        Interlocked.Increment(ref consumerSeen);
                    }
                }
            }, cts.Token);

            await producer.WaitAsync(cts.Token);
            await consumer.WaitAsync(cts.Token);

            Assert.Equal(count, consumerSeen);
        }

        [FlakyFact(10, Timeout = 30_000)]
        public void ConcurrentDisposeOfDifferentOwners_IsSafe()
        {
            const int threads = 8;
            const int iterations = 10_000;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var pool = new MemoryOwnerPool<int>(16);

            // Each thread disposes its own owner; owners never cross threads
            Parallel.For(0, threads, new ParallelOptions { CancellationToken = cts.Token }, t =>
            {
                for (var i = 0; i < iterations; i++)
                {
                    using var owner = pool.Allocate(16);
                    owner.Span.Fill(t);
                    Assert.Equal(t, owner[0]);
                }
            });
        }
    }
}
