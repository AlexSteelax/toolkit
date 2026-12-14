namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

public static partial class RingBufferTests
{
    public sealed class Queue
    {
        [Fact]
        public void EnqueueDequeue_PreservesOrder()
        {
            var ring = Create(4);
            for (var i = 0; i < 4; i++)
                Assert.True(ring.TryEnqueue(i + 1));

            Assert.Equal(4, ring.Count);
            Assert.False(ring.TryEnqueue(5));

            for (var i = 0; i < 4; i++)
            {
                Assert.True(ring.TryDequeue(out var item));
                Assert.Equal(i + 1, item);
            }

            Assert.True(ring.IsEmpty);
            Assert.Equal(0, ring.Count);
        }

        [Fact]
        public void TryEnqueue_Full_ReturnsFalse()
        {
            var ring = Create(2);

            Assert.True(ring.TryEnqueue(1));
            Assert.True(ring.TryEnqueue(2));
            Assert.False(ring.TryEnqueue(3));
            Assert.Equal(2, ring.Count);
        }

        [Fact]
        public void TryDequeue_Empty_ReturnsFalse()
        {
            var ring = Create(2);

            Assert.False(ring.TryDequeue(out _));
            Assert.True(ring.IsEmpty);
        }

        [Fact]
        public void WrapAround_ContinuesFifo()
        {
            var ring = Create(3);

            ring.TryEnqueue(1);
            ring.TryEnqueue(2);
            ring.TryEnqueue(3);
            ring.TryDequeue(out _);
            ring.TryDequeue(out _);
            ring.TryEnqueue(4);
            ring.TryEnqueue(5);
            ring.TryDequeue(out _);
            ring.TryDequeue(out _);
            ring.TryEnqueue(6);   // the tail wraps past 2*capacity
            ring.TryEnqueue(7);

            Assert.Equal(3, ring.Count);
            Assert.True(ring.TryDequeue(out var first));
            Assert.True(ring.TryDequeue(out var second));
            Assert.True(ring.TryDequeue(out var third));
            Assert.Equal(new[] { 5, 6, 7 }, new[] { first, second, third });
            Assert.True(ring.IsEmpty);
        }
    }
}