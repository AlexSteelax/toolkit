namespace Steelax.Toolkit.HighPerformance.Tests;

public static partial class AdvanceBitOperationsTests
{
    public sealed class TryPopBit
    {
        [Fact]
        public void SingleBit_ReturnsSlotAndClearsMask()
        {
            var mask = 4u; // slot 2

            var removed = AdvanceBitOperations.TryPopBit(ref mask, out var index);

            Assert.True(removed);
            Assert.Equal(2, index);
            Assert.Equal(0u, mask);
        }

        [Fact]
        public void MultipleBits_ReturnsInAscendingOrder()
        {
            var mask = 0b10101u; // slots 0, 2, 4

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var i0));
            Assert.Equal(0, i0);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var i2));
            Assert.Equal(2, i2);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var i4));
            Assert.Equal(4, i4);

            Assert.False(AdvanceBitOperations.HasAnyBits(mask));
        }

        [Fact]
        public void Empty_ReturnsFalseAndLeavesMask()
        {
            var mask = 0u;

            var removed = AdvanceBitOperations.TryPopBit(ref mask, out _);

            Assert.False(removed);
            Assert.Equal(0u, mask);
        }

        [Fact]
        public void AllBits_PopsInAscendingOrder()
        {
            var mask = 0b1111u; // slots 0..3

            for (var expected = 0; expected < 4; expected++)
            {
                Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var actual));
                Assert.Equal(expected, actual);
            }

            Assert.False(AdvanceBitOperations.TryPopBit(ref mask, out _));
        }

        [Fact]
        public void WithOffset_PopsCyclicallyFromOffset()
        {
            var mask = 0b111u; // slots 0, 1, 2

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var first, 2));
            Assert.Equal(2, first);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var second, 2));
            Assert.Equal(0, second);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var third, 2));
            Assert.Equal(1, third);

            Assert.False(AdvanceBitOperations.HasAnyBits(mask));
        }

        [Fact]
        public void WithOffset_BelowLowestSetSlot_ReturnsNextSetSlot()
        {
            var mask = 0b10100u; // slots 2, 4

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var index, 1));

            Assert.Equal(2, index);
            Assert.Equal(0b10000u, mask); // slot 4
        }

        [Fact]
        public void WithOffset_EqualToTopSetSlot_WrapsAround()
        {
            var mask = 0b1000001u; // slots 0, 6

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var top, 6));
            Assert.Equal(6, top);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var wrapped, 6));
            Assert.Equal(0, wrapped);
        }

        [Fact]
        public void WithOffset_Zero_PreservesAscendingOrder()
        {
            var mask = 0b1010u; // slots 1, 3

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var first, 0));
            Assert.Equal(1, first);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var second, 0));
            Assert.Equal(3, second);

            Assert.False(AdvanceBitOperations.HasAnyBits(mask));
        }

        [Theory]
        [InlineData(0b111u, 0u, 0, 0b110u)]
        [InlineData(0b111u, 2u, 2, 0b011u)]
        [InlineData(0b10100u, 1u, 2, 0b10000u)]
        [InlineData(0b10100u, 3u, 4, 0b100u)]
        [InlineData(0b1000001u, 6u, 6, 1u)]
        [InlineData(1u, 1u, 0, 0u)]
        [InlineData(0x8000_0000u, 0u, 31, 0u)]
        [InlineData(0x8000_0001u, 31u, 31, 1u)]
        [InlineData(0b111u, 32u, 0, 0b110u)] // 32 % 32 == 0
        [InlineData(0b111u, 34u, 2, 0b011u)] // 34 % 32 == 2
        [InlineData(0b10100u, 33u, 2, 0b10000u)] // 33 % 32 == 1
        [InlineData(0b1000001u, 38u, 6, 1u)] // 38 % 32 == 6
        [InlineData(0b1000001u, 62u, 0, 0b1000000u)] // 62 % 32 == 30
        [InlineData(0b111u, 100u, 0, 0b110u)] // 100 % 32 == 4
        [InlineData(0x8000_0001u, uint.MaxValue, 31, 1u)] // uint.MaxValue % 32 == 31
        [InlineData(0x8000_0001u, 33u, 31, 1u)] // 33 % 32 == 1
        public void WithVariousMasksAndOffsets_PopsExpectedSlot(uint mask, uint offset, int expectedIndex, uint expectedRestMask)
        {
            var rest = mask;

            var removed = AdvanceBitOperations.TryPopBit(ref rest, out var index, offset);

            Assert.True(removed);
            Assert.Equal(expectedIndex, index);
            Assert.Equal(expectedRestMask, rest);
        }

        [Fact]
        public void WithOffsetBeyond31_PopsCyclicallyFromOffsetModulo32()
        {
            var mask = 0b111u; // slots 0, 1, 2
            const uint offset = 34; // 34 % 32 == 2

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var first, offset));
            Assert.Equal(2, first);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var second, offset));
            Assert.Equal(0, second);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var third, offset));
            Assert.Equal(1, third);

            Assert.False(AdvanceBitOperations.HasAnyBits(mask));
        }

        [Fact]
        public void WithOffsetEqualTo32_PreservesAscendingOrder()
        {
            var mask = 0b1010u; // slots 1, 3

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var first, 32));
            Assert.Equal(1, first);

            Assert.True(AdvanceBitOperations.TryPopBit(ref mask, out var second, 32));
            Assert.Equal(3, second);

            Assert.False(AdvanceBitOperations.HasAnyBits(mask));
        }
    }
}