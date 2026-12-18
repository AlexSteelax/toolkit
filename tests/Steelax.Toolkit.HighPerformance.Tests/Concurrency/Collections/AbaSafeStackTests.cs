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
        public void PopOnEmpty_AllocatesFreshSlotsThenExhausts()
        {
            var stack = new AbaSafeStack<Item>(4);

            // Empty chain hands out fresh slots up to the budget
            for (var i = 0; i < 4; i++)
            {
                Assert.Null(stack.Pop(out var slot));
                Assert.Equal(i, slot);
            }

            // Budget exhausted
            Assert.Null(stack.Pop(out var exhausted));
            Assert.Equal(-1, exhausted);
        }

        [Fact]
        public void PushThenPop_ReturnsSameItemAndSlot()
        {
            var stack = new AbaSafeStack<Item>(4);
            var item = new Item(42);

            stack.Push(item, slotIndex: 2);
            Assert.Same(item, stack.Pop(out var slot));
            Assert.Equal(2, slot);
        }

        [Fact]
        public void PushMultiple_PopsInLifoOrder()
        {
            var stack = new AbaSafeStack<Item>(4);
            var first = new Item(1);
            var second = new Item(2);
            var third = new Item(3);

            stack.Push(first, slotIndex: 0);
            stack.Push(second, slotIndex: 1);
            stack.Push(third, slotIndex: 2);

            Assert.Same(third, stack.Pop(out var slot));
            Assert.Equal(2, slot);

            Assert.Same(second, stack.Pop(out slot));
            Assert.Equal(1, slot);

            Assert.Same(first, stack.Pop(out slot));
            Assert.Equal(0, slot);

            // Chain empty now — a fresh slot is handed out (the counter starts from zero
            // because no slot was ever acquired via Pop)
            Assert.Null(stack.Pop(out slot));
            Assert.Equal(0, slot);
        }

        [Fact]
        public void PushWithOutOfRangeSlot_IsIgnored()
        {
            var stack = new AbaSafeStack<Item>(4);

            stack.Push(new Item(1), slotIndex: -1);
            stack.Push(new Item(2), slotIndex: 4);

            // The chain is untouched — a fresh slot is handed out instead
            Assert.Null(stack.Pop(out var slot));
            Assert.Equal(0, slot);
        }

        [Fact]
        public void PopClearsSlot_AllowsRepushToSameSlot()
        {
            var stack = new AbaSafeStack<Item>(4);
            var item = new Item(7);

            stack.Push(item, slotIndex: 1);
            Assert.Same(item, stack.Pop(out var slot));
            Assert.Equal(1, slot);

            stack.Push(item, slotIndex: 1);
            Assert.Same(item, stack.Pop(out slot));
            Assert.Equal(1, slot);
        }

        [Fact]
        public void Clear_EmptiesStack()
        {
            var stack = new AbaSafeStack<Item>(4);

            stack.Push(new Item(1), slotIndex: 0);
            stack.Push(new Item(2), slotIndex: 1);
            stack.Push(new Item(3), slotIndex: 2);

            stack.Clear();

            // Chain is empty after Clear (no fresh slot is allocated by Clear itself)
            Assert.Null(stack.Pop(out var slot));
            Assert.Equal(0, slot);
        }

        [Fact]
        public void PrefilledSlots_PopMatchesSlotItem()
        {
            var stack = new AbaSafeStack<Item>(8);
            var items = new Item[8];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = new Item(i);
                stack.Push(items[i], slotIndex: i);
            }

            while (stack.Pop(out var slot) is { } item)
            {
                Assert.Same(items[slot], item);
            }
        }
    }
}
