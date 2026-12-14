namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

public static partial class RingBufferTests
{
    public sealed class Overwrite
    {
        [Fact]
        public void Full_DropsOldest()
        {
            var ring = Create(3);

            ring.TryEnqueue(1);
            ring.TryEnqueue(2);
            ring.TryEnqueue(3);
            ring.EnqueueOverwrite(4);
            ring.EnqueueOverwrite(5);

            Assert.Equal(3, ring.Count);
            Assert.True(ring.TryDequeue(out var first));
            Assert.True(ring.TryDequeue(out var second));
            Assert.True(ring.TryDequeue(out var third));
            Assert.Equal(new[] { 3, 4, 5 }, new[] { first, second, third });
        }

        [Fact]
        public void NotFull_Appends()
        {
            var ring = Create(3);

            ring.EnqueueOverwrite(1);
            ring.EnqueueOverwrite(2);

            Assert.Equal(2, ring.Count);
            Assert.True(ring.TryDequeue(out var first));
            Assert.Equal(1, first);
        }
    }
}