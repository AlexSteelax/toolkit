using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Concurrency.Collections;

/// <summary>
/// Bounded, allocation-free lock-free LIFO stack immune to the ABA problem.
/// <para>
/// Items occupy fixed slots (0..<see cref="Capacity"/>-1); the stack head is a packed 64-bit value:
/// lower 32 bits hold the top slot index, upper 32 bits hold a monotonic tag that is incremented on
/// every successful push/pop. Even if the same slot is pushed and popped repeatedly, a stale compare-and-swap
/// is rejected because the tag changed.
/// </para>
/// <para>
/// <see cref="Pop"/> is the single way to acquire a slot: it returns the item previously pushed into it
/// (a recycled item), or <c>null</c> with a fresh slot index when the slot has never been used yet, or
/// <c>null</c> with <c>-1</c> when the budget is exhausted. An item must be pushed back to exactly the
/// slot it was acquired from (see <see cref="Push"/>); pushing to an out-of-range slot silently drops
/// the item to the GC.
/// </para>
/// </summary>
/// <typeparam name="T">The pooled item type (reference type).</typeparam>
[PublicAPI]
public sealed class AbaSafeStack<T> where T : class
{
    private const uint EmptyIndex = uint.MaxValue;

    private readonly T?[] _items;
    private readonly int[] _next;
    private ulong _head;     // [63..32]: ABA tag | [31..0]: top slot index
    private int _allocated;  // number of slots handed out so far (fresh-slot counter)

    /// <summary>
    /// Creates a stack with the given number of fixed slots.
    /// </summary>
    public AbaSafeStack(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _items = new T?[capacity];
        _next = new int[capacity];

        // Initially empty: top index = EmptyIndex, tag = 0
        _head = EmptyIndex;
    }

    /// <summary>The number of fixed slots in the stack.</summary>
    public int Capacity => _items.Length;

    /// <summary>
    /// Acquires a slot and returns the item stored in it, if any.
    /// <list type="bullet">
    /// <item>non-null item + slot: a recycled item previously pushed via <see cref="Push"/>;</item>
    /// <item>null item + valid slot: a fresh slot never used before — create the item and bind it to the slot;</item>
    /// <item>null item + slot <c>-1</c>: the fixed budget is exhausted — no slot available.</item>
    /// </list>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T? Pop(out int slotIndex)
    {
        var head = Volatile.Read(ref _head);

        while ((uint)head != EmptyIndex)
        {
            var index = (uint)head;
            var tag = (uint)(head >> 32);
            var nextIndex = _next[index];
            var nextIndexUnsigned = nextIndex < 0 ? EmptyIndex : (uint)nextIndex;

            // New head: next slot in the chain, tag bumped to invalidate stale CAS attempts
            var newHead = ((ulong)(tag + 1) << 32) | nextIndexUnsigned;

            var prevHead = Interlocked.CompareExchange(ref _head, newHead, head);
            if (prevHead == head)
            {
                // The slot is exclusive after the CAS; read it and clear it. The volatile ops pair with
                // the release ordering of the next push's CAS when the slot is re-linked.
                var item = Volatile.Read(ref _items[index]);
                if (item is null)
                {
                    throw new InvalidOperationException($"AbaSafeStack.Pop: slot {index} is empty");
                }
                Volatile.Write(ref _items[index], null); // Release the reference
                slotIndex = (int)index;
                return item;
            }

            head = prevHead;
        }

        // The chain is empty: hand out a fresh slot up to the budget, or report exhaustion.
        // Fresh ids are strictly greater than every previously handed-out slot, so they can never
        // collide with a slot that is already in the chain.
        var allocated = Interlocked.Increment(ref _allocated);
        if (allocated <= _items.Length)
        {
            slotIndex = allocated - 1;
            return null;
        }

        slotIndex = -1;
        return null;
    }

    /// <summary>
    /// Pushes <paramref name="item"/> into <paramref name="slotIndex"/>.
    /// <para>
    /// Slots out of range (e.g. a transient item created beyond the fixed budget) are ignored and the
    /// item is dropped to the GC. The item must be bound to exactly the slot it was acquired from via
    /// <see cref="Pop"/>.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(T item, int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_items.Length)
            return;

        // The slot must be empty (its item was previously extracted via Pop)
        Debug.Assert(Volatile.Read(ref _items[slotIndex]) is null, "Push: slot already contains an item");

        // A plain write is sufficient: the following CompareExchange is a full memory barrier
        // that publishes the write to any thread observing the new _head
        _items[slotIndex] = item;
        var head = Volatile.Read(ref _head);

        while (true)
        {
            var topIndex = (uint)head;
            var tag = (uint)(head >> 32);

            // Link this slot to the current top
            _next[slotIndex] = topIndex == EmptyIndex ? -1 : (int)topIndex;

            // New head: this slot, tag bumped
            var newHead = ((ulong)(tag + 1) << 32) | (uint)slotIndex;

            var prevHead = Interlocked.CompareExchange(ref _head, newHead, head);
            if (prevHead == head)
            {
                return;
            }

            head = prevHead;
        }
    }

    /// <summary>
    /// Removes and discards all items currently in the stack.
    /// <para>
    /// Destructive: the items are dropped for good, so the fixed budget is lost permanently. Must be
    /// called only when no producers are active (e.g. pool shutdown); under concurrent pushes the
    /// method keeps draining and may never terminate.
    /// </para>
    /// </summary>
    public void Clear()
    {
        while ((uint)Volatile.Read(ref _head) != EmptyIndex)
        {
            Pop(out _);
        }
    }
}
