using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

public static partial class RingBufferTests
{
    public sealed class Peek
    {
        [Fact]
        public void Peek_ReturnsHead_WithoutRemoving()
        {
            var ring = Create(3);
            ring.TryEnqueue(1);
            ring.TryEnqueue(2);

            ref var head = ref ring.Peek();
            Assert.False(Unsafe.IsNullRef(ref head));
            Assert.Equal(1, head);
            Assert.Equal(2, ring.Count);
        }

        [Fact]
        public void Peek_Empty_ReturnsNullRef()
        {
            var ring = Create(2);

            ref var head = ref ring.Peek();
            Assert.True(Unsafe.IsNullRef(ref head));
        }

        [Fact]
        public void PeekLast_ReturnsTail()
        {
            var ring = Create(3);
            ring.TryEnqueue(1);
            ring.TryEnqueue(2);
            ring.TryEnqueue(3);

            ref var last = ref ring.PeekLast();
            Assert.False(Unsafe.IsNullRef(ref last));
            Assert.Equal(3, last);
        }

        [Fact]
        public void PeekLast_Empty_ReturnsNullRef()
        {
            var ring = Create(2);

            ref var last = ref ring.PeekLast();
            Assert.True(Unsafe.IsNullRef(ref last));
        }

        [Fact]
        public void PeekLast_OverwriteInPlace_ReplacesTail()
        {
            var ring = Create(3);
            ring.TryEnqueue(1);
            ring.TryEnqueue(2);

            ref var last = ref ring.PeekLast();
            last = 20;

            Assert.True(ring.TryDequeue(out var first));
            Assert.Equal(1, first);
            Assert.True(ring.TryDequeue(out var second));
            Assert.Equal(20, second);
        }

        [Fact]
        public void PeekLast_AfterWrap_ReturnsTail()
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
            ring.TryEnqueue(6);   // the tail wraps to zero

            ref var last = ref ring.PeekLast();
            Assert.Equal(6, last);
        }
    }
}