using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Primitives;

/// <summary>
///     A fixed-capacity FIFO ring buffer over an array. Enqueue/dequeue advance head/tail virtual cursors
///     that wrap past <c>2 * capacity</c>, so the underlying array is reused without copying. All element
///     access goes through the plain array indexer.
/// </summary>
/// <typeparam name="TElement"></typeparam>
[PublicAPI]
public struct RingBuffer<TElement> : IRingBuffer<TElement>
{
    private readonly TElement[] _buffer;
    private uint _head;
    private uint _tail;

    /// <summary>
    ///     Creates a ring buffer over a newly allocated array of <paramref name="capacity" /> elements.
    /// </summary>
    /// <param name="capacity">The capacity of the ring buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity" /> is not positive.</exception>
    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _buffer = new TElement[capacity];
        _head = 0;
        _tail = 0;
    }

    /// <summary>
    ///     Creates a ring buffer over the caller-provided array.
    /// </summary>
    /// <param name="buffer">The backing array; its entire length becomes the capacity.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer" /> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="buffer" /> is empty.</exception>
    public RingBuffer(TElement[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfZero(buffer.Length);

        _buffer = buffer;
        _head = 0;
        _tail = 0;
    }

    /// <summary>
    ///     The number of elements the ring buffer can hold.
    /// </summary>
    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _buffer.Length;
    }

    /// <summary>
    ///     The number of elements currently in the ring buffer.
    /// </summary>
    public readonly int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var doubleCapacity = (uint)Capacity << 1;
            var diff = _tail - _head;
            // When _tail < _head the unsigned subtraction yields a large value (> doubleCapacity);
            // adding doubleCapacity in an unchecked context restores the exact element count.
            return (int)(_tail >= _head ? diff : unchecked(diff + doubleCapacity));
        }
    }

    /// <summary>
    ///     Whether the ring buffer contains no elements.
    /// </summary>
    public readonly bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _head == _tail;
    }

    /// <summary>
    ///     Attempts to enqueue <paramref name="item" /> at the tail.
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    /// <returns><c>true</c> if the item was enqueued; <c>false</c> if the ring buffer is full.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEnqueue(TElement item)
    {
        var capacity = (uint)Capacity;
        if ((uint)Count == capacity)
            return false;

        _buffer[(int)ToPhysical(_tail, capacity)] = item;
        _tail = Advance(_tail, capacity);
        return true;
    }

    /// <summary>
    ///     Enqueues <paramref name="item" /> at the tail, overwriting the oldest element when full.
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnqueueOverwrite(TElement item)
    {
        var capacity = (uint)Capacity;
        if ((uint)Count == capacity)
            _head = Advance(_head, capacity);

        _buffer[(int)ToPhysical(_tail, capacity)] = item;
        _tail = Advance(_tail, capacity);
    }

    /// <summary>
    ///     Attempts to dequeue the oldest element (the head).
    /// </summary>
    /// <param name="item">The dequeued element, or <c>default</c> when empty.</param>
    /// <returns><c>true</c> if an element was dequeued; <c>false</c> if the ring buffer is empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryDequeue([MaybeNullWhen(false)] out TElement item)
    {
        if (_head == _tail)
        {
            item = default;
            return false;
        }

        var capacity = (uint)Capacity;
        var physicalHead = (int)ToPhysical(_head, capacity);

        item = _buffer[physicalHead];

        if (RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            _buffer[physicalHead] = default!;

        _head = Advance(_head, capacity);
        return true;
    }

    /// <summary>
    ///     Returns a reference to the first enqueued element (the head), without removing it.
    ///     Returns a null reference (<see cref="Unsafe.IsNullRef{T}" />) when the ring buffer is empty — check
    ///     <see cref="IsEmpty" /> before dereferencing.
    /// </summary>
    /// <returns>A reference to the first enqueued element, or a null reference when empty.</returns>
    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TElement Peek()
    {
        if (_head == _tail)
            return ref Unsafe.NullRef<TElement>();

        return ref _buffer[(int)ToPhysical(_head, (uint)Capacity)];
    }

    /// <summary>
    ///     Returns a reference to the last enqueued element (the tail), without removing it. Pairs with
    ///     <see cref="EnqueueOverwrite" />: the caller inspects the tail (or overwrites it in place through the
    ///     reference) to decide whether the new value should replace it. Returns a null reference
    ///     (<see cref="Unsafe.IsNullRef{T}" />) when the ring buffer is empty — check <see cref="IsEmpty" /> before
    ///     dereferencing.
    /// </summary>
    /// <returns>A reference to the last enqueued element, or a null reference when empty.</returns>
    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TElement PeekLast()
    {
        if (_head == _tail)
            return ref Unsafe.NullRef<TElement>();

        var capacity = (uint)Capacity;
        var physicalTail = ToPhysical(_tail, capacity);
        var physicalLast = (physicalTail + capacity - 1) % capacity;

        return ref _buffer[(int)physicalLast];
    }

    /// <summary>
    ///     Returns a reference to the element at forward index <paramref name="index" /> (0 is the head).
    /// </summary>
    /// <param name="index">The forward index of the element, relative to the head.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index" /> is out of range.</exception>
    public ref TElement this[int index]
    {
        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var capacity = (uint)Capacity;
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));

            var physicalIndex = ToPhysical(_head, capacity) + (uint)index;
            if (physicalIndex >= capacity)
                physicalIndex -= capacity;

            return ref _buffer[(int)physicalIndex];
        }
    }

    /// <summary>
    ///     Removes all elements from the ring buffer. Reference-type elements are cleared to release them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        if (_head != _tail && RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
        {
            for (var i = 0; i < Capacity; i++)
                _buffer[i] = default!;
        }

        _head = 0;
        _tail = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ToPhysical(uint virtualIndex, uint capacity)
        => virtualIndex >= capacity ? virtualIndex - capacity : virtualIndex;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Advance(uint virtualIndex, uint capacity)
    {
        virtualIndex++;
        return virtualIndex == capacity << 1 ? 0 : virtualIndex;
    }
}
