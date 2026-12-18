using System.Diagnostics.CodeAnalysis;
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
/// An item must be pushed to exactly the slot it was popped from (see the <c>TryPop</c> method);
/// pushing with an out-of-range slot index returns <c>false</c> and drops the item to the GC.
/// </para>
/// </summary>
/// <typeparam name="T">The pooled item type (reference type).</typeparam>
[PublicAPI]
public sealed class AbaSafeStack<T> where T : class
{
    private const uint EmptyIndex = uint.MaxValue;

    private readonly T?[] _items;
    private readonly int[] _next;
    private ulong _head; // [63..32]: ABA tag | [31..0]: top slot index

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
    /// Attempts to pop the top item. On success returns <c>true</c>, the item and its slot index
    /// (to be passed back to <see cref="TryPush"/>); on failure (empty stack) returns <c>false</c>,
    /// <paramref name="item"/> is <c>null</c> and <paramref name="slotIndex"/> is <c>-1</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPop([MaybeNullWhen(false)] out T item, out int slotIndex)
    {
        var head = Volatile.Read(ref _head);

        while (true)
        {
            var index = (uint)head;
            if (index == EmptyIndex)
            {
                item = null;
                slotIndex = -1;
                return false;
            }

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
                item = Volatile.Read(ref _items[index]);
                if (item is null)
                {
                    throw new InvalidOperationException($"AbaSafeStack.TryPop: slot {index} is empty");
                }
                Volatile.Write(ref _items[index], null); // Release the reference
                slotIndex = (int)index;
                return true;
            }

            head = prevHead;
        }
    }

    /// <summary>
    /// Attempts to push <paramref name="item"/> into <paramref name="slotIndex"/>. Returns <c>false</c>
    /// (and does not touch the stack) when the slot is out of range, e.g. a fallback item created beyond
    /// the fixed budget.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPush(T item, int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_items.Length)
            return false;

        // The slot must be empty (its item was previously extracted via TryPop)
        Debug.Assert(Volatile.Read(ref _items[slotIndex]) is null, "TryPush: slot already contains an item");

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
                return true;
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
        while (TryPop(out _, out _)) { }
    }
}
