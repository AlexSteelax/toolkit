namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

public static partial class RingBufferTests
{
    public sealed class Access
    {
        [Fact]
        public void Indexer_ReturnsForwardElements()
        {
            var ring = Create(4);
            ring.TryEnqueue(10);
            ring.TryEnqueue(20);
            ring.TryEnqueue(30);

            Assert.Equal(10, ring[0]);
            Assert.Equal(20, ring[1]);
            Assert.Equal(30, ring[2]);
        }

        [Fact]
        public void Indexer_AfterWrap_WrapsForward()
        {
            var ring = Create(3);
            ring.TryEnqueue(1);
            ring.TryEnqueue(2);
            ring.TryEnqueue(3);
            ring.TryDequeue(out _);
            ring.TryDequeue(out _);
            ring.TryEnqueue(4);
            ring.TryEnqueue(5);

            Assert.Equal(3, ring[0]);
            Assert.Equal(4, ring[1]);
            Assert.Equal(5, ring[2]);
        }

        [Fact]
        public void Indexer_OutOfRange_Throws()
        {
            var ring = Create(2);
            ring.TryEnqueue(1);

            Assert.Throws<ArgumentOutOfRangeException>(() => ring[1]);
        }

        [Fact]
        public void Clear_Empties()
        {
            var ring = Create(3);
            ring.TryEnqueue(1);
            ring.TryEnqueue(2);

            ring.Clear();

            Assert.True(ring.IsEmpty);
            Assert.Equal(0, ring.Count);
            Assert.False(ring.TryDequeue(out _));
        }
    }
}