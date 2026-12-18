using Steelax.Toolkit.HighPerformance.Concurrency.Collections;

namespace Steelax.Toolkit.HighPerformance.Tests.Concurrency.Collections;

/// <summary>
/// Unit tests for the <see cref="AbaSafeStack{T}"/> bounded lock-free LIFO stack.
/// </summary>
public static partial class AbaSafeStackTests
{
    private sealed class Item(int id)
    {
        public int Id { get; } = id;
    }

    public sealed class Functional
    {
        [Fact]
        public void PopFromEmpty_ReturnsFalseNullAndMinusOne()
        {
            var stack = new AbaSafeStack<Item>(4);

            Assert.False(stack.TryPop(out var item, out var slot));
            Assert.Null(item);
            Assert.Equal(-1, slot);
        }

        [Fact]
        public void PushThenPop_ReturnsSameItemAndSlot()
        {
            var stack = new AbaSafeStack<Item>(4);
            var item = new Item(42);

            Assert.True(stack.TryPush(item, slotIndex: 2));
            Assert.True(stack.TryPop(out var popped, out var slot));
            Assert.Same(item, popped);
            Assert.Equal(2, slot);
        }

        [Fact]
        public void PushMultiple_PopsInLifoOrder()
        {
            var stack = new AbaSafeStack<Item>(4);
            var first = new Item(1);
            var second = new Item(2);
            var third = new Item(3);

            Assert.True(stack.TryPush(first, slotIndex: 0));
            Assert.True(stack.TryPush(second, slotIndex: 1));
            Assert.True(stack.TryPush(third, slotIndex: 2));

            Assert.True(stack.TryPop(out var item, out var slot));
            Assert.Same(third, item);
            Assert.Equal(2, slot);

            Assert.True(stack.TryPop(out item, out slot));
            Assert.Same(second, item);
            Assert.Equal(1, slot);

            Assert.True(stack.TryPop(out item, out slot));
            Assert.Same(first, item);
            Assert.Equal(0, slot);

            Assert.False(stack.TryPop(out item, out slot));
            Assert.Null(item);
            Assert.Equal(-1, slot);
        }

        [Fact]
        public void PushWithOutOfRangeSlot_ReturnsFalse()
        {
            var stack = new AbaSafeStack<Item>(4);

            Assert.False(stack.TryPush(new Item(1), slotIndex: -1));
            Assert.False(stack.TryPush(new Item(2), slotIndex: 4));
            Assert.False(stack.TryPop(out var item, out var slot));
            Assert.Null(item);
            Assert.Equal(-1, slot);
        }

        [Fact]
        public void PopClearsSlot_AllowsRepushToSameSlot()
        {
            var stack = new AbaSafeStack<Item>(4);
            var item = new Item(7);

            Assert.True(stack.TryPush(item, slotIndex: 1));
            Assert.True(stack.TryPop(out var popped, out var slot));
            Assert.Same(item, popped);
            Assert.Equal(1, slot);

            Assert.True(stack.TryPush(item, slotIndex: 1));
            Assert.True(stack.TryPop(out popped, out slot));
            Assert.Same(item, popped);
            Assert.Equal(1, slot);
        }

        [Fact]
        public void Clear_EmptiesStack()
        {
            var stack = new AbaSafeStack<Item>(4);

            stack.TryPush(new Item(1), slotIndex: 0);
            stack.TryPush(new Item(2), slotIndex: 1);
            stack.TryPush(new Item(3), slotIndex: 2);

            stack.Clear();

            Assert.False(stack.TryPop(out _, out _));
        }

        [Fact]
        public void PrefilledSlots_PopMatchesSlotItem()
        {
            var stack = new AbaSafeStack<Item>(8);
            var items = new Item[8];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = new Item(i);
                Assert.True(stack.TryPush(items[i], slotIndex: i));
            }

            while (stack.TryPop(out var item, out var slot))
            {
                Assert.Same(items[slot], item);
            }
        }
    }
}
