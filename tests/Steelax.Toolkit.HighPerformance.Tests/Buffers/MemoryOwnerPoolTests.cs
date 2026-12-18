using System.Buffers;
using Steelax.Toolkit.HighPerformance.Buffers;

namespace Steelax.Toolkit.HighPerformance.Tests.Buffers;

/// <summary>
/// Unit tests for the <see cref="MemoryOwnerPool{T}"/> pooled buffer factory.
/// </summary>
public static partial class MemoryOwnerPoolTests
{
    private sealed class CountingPool : ArrayPool<int>
    {
        private int _rents;
        private int _returns;

        public int Rents => Volatile.Read(ref _rents);
        public int Returns => Volatile.Read(ref _returns);

        public override int[] Rent(int minimumLength)
        {
            Interlocked.Increment(ref _rents);
            return new int[Math.Max(16, minimumLength)];
        }

        public override void Return(int[] array, bool clearArray = false)
        {
            Interlocked.Increment(ref _returns);
        }
    }

    public sealed class Functional
    {
        [Fact]
        public void Constructor_ZeroOrNegativeCapacity_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryOwnerPool<int>(capacity: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryOwnerPool<int>(capacity: -1));
        }

        [Fact]
        public void Allocate_NegativeSize_Throws()
        {
            var pool = new MemoryOwnerPool<int>();

            Assert.Throws<ArgumentOutOfRangeException>(() => pool.Allocate(-1));
        }

        [Fact]
        public void Allocate_ExactStrategy_ReportsRequestedLength()
        {
            var pool = new MemoryOwnerPool<int>();

            using var owner = pool.Allocate(32);

            Assert.Equal(32, owner.Length);
            Assert.Equal(32, owner.Span.Length);
            Assert.Equal(32, owner.Memory.Length);
        }

        [Fact]
        public void Allocate_FillStrategy_ReportsAtLeastRequestedLength()
        {
            var pool = new MemoryOwnerPool<int>(capacityStrategy: CapacityStrategy.Fill);

            for (var size = 1; size <= 1024; size *= 2)
            {
                using var owner = pool.Allocate(size);
                Assert.True(owner.Length >= size, $"Fill strategy should report at least {size}, got {owner.Length}");
            }
        }

        [Fact]
        public void Allocate_Zero_ReturnsEmptyOwner()
        {
            var pool = new MemoryOwnerPool<int>();

            var owner = pool.Allocate(0);

            Assert.Equal(0, owner.Length);
            Assert.True(owner.Span.IsEmpty);

            owner.Dispose();
            owner.Dispose();
        }

        [Fact]
        public void Dispose_ReturnsArrayExactlyOnce()
        {
            var counting = new CountingPool();
            var pool = new MemoryOwnerPool<int>(counting, capacity: 8);

            var owner = pool.Allocate(32);
            owner.Dispose();
            owner.Dispose();

            Assert.Equal(1, counting.Rents);
            Assert.Equal(1, counting.Returns);

            for (var i = 0; i < 100; i++)
            {
                pool.Allocate(32).Dispose();
            }

            Assert.Equal(101, counting.Rents);
            Assert.Equal(101, counting.Returns);
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            var pool = new MemoryOwnerPool<int>();

            var owner = pool.Allocate(16);

            owner.Dispose();
            owner.Dispose();
        }

        [Fact]
        public void UseAfterDispose_Throws()
        {
            var pool = new MemoryOwnerPool<int>();
            var owner = pool.Allocate(16);

            owner.Dispose();

            Assert.Throws<ObjectDisposedException>(() => _ = owner.Span);
            Assert.Throws<ObjectDisposedException>(() => _ = owner.Memory);
            Assert.Throws<ObjectDisposedException>(() => _ = owner[0]);
            Assert.Throws<ObjectDisposedException>(() => _ = owner.DangerousGetArray());
        }

        [Fact]
        public void RentReturn_ReturnsSameWrapperOnSameThread()
        {
            var pool = new MemoryOwnerPool<int>();

            var first = pool.Allocate(1);
            first.Dispose();

            // LIFO: returning to the stack puts it on top, so the next rent gets the same object
            var second = pool.Allocate(1);

            Assert.Same(first, second);
            second.Dispose();
        }

        [Fact]
        public void Indexer_And_Enumerator_ReadSegment()
        {
            var pool = new MemoryOwnerPool<int>();
            using var owner = pool.Allocate(4);
            owner.Span.Fill(7);

            for (var i = 0; i < owner.Length; i++)
            {
                Assert.Equal(7, owner[i]);
            }

            var sum = 0;
            foreach (var value in owner)
            {
                sum += value;
            }

            Assert.Equal(28, sum);
        }

        [Fact]
        public void Enumerator_ThrowsAfterDispose()
        {
            var pool = new MemoryOwnerPool<int>();
            var owner = pool.Allocate(8);
            owner.Span.Fill(1);

            var enumerator = owner.GetEnumerator();
            Assert.True(enumerator.MoveNext());
            Assert.Equal(1, enumerator.Current);

            owner.Dispose();

            Assert.Throws<ObjectDisposedException>(() => enumerator.MoveNext());
        }

        [Fact]
        public void Slice_TransfersSegmentAndCompoundsOffset()
        {
            var pool = new MemoryOwnerPool<int>();
            using var owner = pool.Allocate(10);
            for (var i = 0; i < 10; i++)
            {
                owner.Span[i] = i;
            }

            var first = owner.Slice(2, 6);

            // The source owner is "consumed" after Slice
            Assert.Throws<ObjectDisposedException>(() => _ = owner.Span);

            Assert.Equal(6, first.Length);
            Assert.Equal(new[] { 2, 3, 4, 5, 6, 7 }, first.Span.ToArray());

            var second = first.Slice(1, 3);
            Assert.Equal(new[] { 3, 4, 5 }, second.Span.ToArray());

            second.Dispose();
        }

        [Fact]
        public void ReferenceTypeBuffer_IsClearedForReuse()
        {
            var pool = new MemoryOwnerPool<string>();

            for (var i = 0; i < 100; i++)
            {
                var owner = pool.Allocate(16);
                owner.Span.Fill("x");
                owner.Dispose();
            }

            using var next = pool.Allocate(16);
            Assert.All(next.Span.ToArray(), value => Assert.Null(value));
        }

        [Fact]
        public void DangerousSlice_AdjustsViewInPlace()
        {
            var pool = new MemoryOwnerPool<int>();
            using var owner = pool.Allocate(10);
            for (var i = 0; i < 10; i++)
            {
                owner.Span[i] = i;
            }

            owner.DangerousSlice(2, 4);

            Assert.Equal(4, owner.Length);
            Assert.Equal(new[] { 2, 3, 4, 5 }, owner.Span.ToArray());
            Assert.Equal(2, owner[0]);

            // Вложенный срез: смещение накапливается
            owner.DangerousSlice(1, 2);
            Assert.Equal(new[] { 3, 4 }, owner.Span.ToArray());
        }

        [Fact]
        public void DangerousSlice_KeepsOwnerRentedAndDisposable()
        {
            var pool = new MemoryOwnerPool<int>();
            var owner = pool.Allocate(10);
            owner.Span.Fill(5);

            owner.DangerousSlice(0, 5);

            Assert.Equal(5, owner.Length);
            Assert.Equal(5, owner[0]);

            owner.Dispose();
            owner.Dispose();
        }

        [Fact]
        public void DangerousSlice_InvalidBounds_Throw()
        {
            var pool = new MemoryOwnerPool<int>();
            using var owner = pool.Allocate(10);

            Assert.Throws<ArgumentOutOfRangeException>(() => owner.DangerousSlice(11, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => owner.DangerousSlice(0, 11));
        }

        [Fact]
        public void DangerousSlice_ThrowsAfterDispose()
        {
            var pool = new MemoryOwnerPool<int>();
            var owner = pool.Allocate(8);

            owner.Dispose();

            Assert.Throws<ObjectDisposedException>(() => owner.DangerousSlice(0, 4));
        }

        [Fact]
        public void DangerousSlice_InvalidatesInFlightEnumerator()
        {
            var pool = new MemoryOwnerPool<int>();
            using var owner = pool.Allocate(8);
            owner.Span.Fill(1);

            var enumerator = owner.GetEnumerator();
            Assert.True(enumerator.MoveNext());

            owner.DangerousSlice(0, 4);

            Assert.Throws<ObjectDisposedException>(() => enumerator.MoveNext());
        }
    }
}
