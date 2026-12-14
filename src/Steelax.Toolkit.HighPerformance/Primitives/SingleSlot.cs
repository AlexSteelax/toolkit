using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Primitives;

/// <summary>
///     A single-slot inline buffer with FIFO semantics over the <see cref="IRingBuffer{TElement}" /> contract.
///     The element is stored directly in the struct — no backing array, no allocation.
/// </summary>
/// <typeparam name="TElement"></typeparam>
[PublicAPI]
public struct SingleSlot<TElement> : IRingBuffer<TElement>
{
    private TElement _value;
    private int _count;

    /// <summary>
    ///     Always <c>1</c>.
    /// </summary>
    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => 1;
    }

    /// <summary>
    ///     The number of elements currently in the buffer: <c>0</c> or <c>1</c>.
    /// </summary>
    public readonly int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _count;
    }

    /// <summary>
    ///     Whether the buffer is empty.
    /// </summary>
    public readonly bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _count == 0;
    }

    /// <summary>
    ///     Attempts to store <paramref name="item" />.
    /// </summary>
    /// <param name="item">The item to store.</param>
    /// <returns><c>true</c> if stored; <c>false</c> if the slot is occupied.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEnqueue(TElement item)
    {
        if (_count == 1)
            return false;

        _value = item;
        _count = 1;
        return true;
    }

    /// <summary>
    ///     Stores <paramref name="item" />, overwriting the existing value when the slot is occupied.
    /// </summary>
    /// <param name="item">The item to store.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnqueueOverwrite(TElement item)
    {
        _value = item;
        _count = 1;
    }

    /// <summary>
    ///     Attempts to take the stored value.
    /// </summary>
    /// <param name="item">The taken value, or <c>default</c> when empty.</param>
    /// <returns><c>true</c> if a value was taken; <c>false</c> if the buffer is empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryDequeue([MaybeNullWhen(false)] out TElement item)
    {
        if (_count == 0)
        {
            item = default;
            return false;
        }

        item = _value;

        if (RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            _value = default!;

        _count = 0;
        return true;
    }

    /// <summary>
    ///     Returns a reference to the stored value, without removing it. Returns a null reference
    ///     (<see cref="Unsafe.IsNullRef{T}" />) when the buffer is empty.
    /// </summary>
    /// <returns>A reference to the stored value, or a null reference when empty.</returns>
    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TElement Peek()
    {
        if (_count == 0)
            return ref Unsafe.NullRef<TElement>();

        return ref _value;
    }

    /// <summary>
    ///     Returns a reference to the stored value (identical to <see cref="Peek" /> in a single-slot buffer).
    ///     Returns a null reference (<see cref="Unsafe.IsNullRef{T}" />) when the buffer is empty.
    /// </summary>
    /// <returns>A reference to the stored value, or a null reference when empty.</returns>
    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TElement PeekLast()
    {
        if (_count == 0)
            return ref Unsafe.NullRef<TElement>();

        return ref _value;
    }

    /// <summary>
    ///     Returns a reference to the stored value at forward index <paramref name="index" /> (only <c>0</c>).
    /// </summary>
    /// <param name="index">The forward index; must be <c>0</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index" /> is not <c>0</c> or the buffer is empty.</exception>
    public ref TElement this[int index]
    {
        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return ref _value;
        }
    }

    /// <summary>
    ///     Removes the stored value. Reference-type elements are cleared to release them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        if (_count != 0 && RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            _value = default!;

        _count = 0;
    }
}
