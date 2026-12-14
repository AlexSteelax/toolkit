using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Primitives;

/// <summary>
///     The public contract shared by the fixed-capacity ring buffer implementations.
/// </summary>
/// <typeparam name="TElement"></typeparam>
[PublicAPI]
public interface IRingBuffer<TElement>
{
    /// <summary>
    ///     The number of elements the ring buffer can hold.
    /// </summary>
    int Capacity { get; }

    /// <summary>
    ///     The number of elements currently in the ring buffer.
    /// </summary>
    int Count { get; }

    /// <summary>
    ///     Whether the ring buffer contains no elements.
    /// </summary>
    bool IsEmpty { get; }

    /// <summary>
    ///     Returns a reference to the element at forward index <paramref name="index" /> (0 is the head).
    /// </summary>
    /// <param name="index">The forward index of the element, relative to the head.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index" /> is out of range.</exception>
    [UnscopedRef]
    ref TElement this[int index] { get; }

    /// <summary>
    ///     Returns a reference to the first enqueued element (the head), without removing it.
    ///     Returns a null reference (<see cref="Unsafe.IsNullRef{T}" />) when the ring buffer is empty.
    /// </summary>
    /// <returns>A reference to the first enqueued element, or a null reference when empty.</returns>
    [UnscopedRef]
    ref TElement Peek();

    /// <summary>
    ///     Returns a reference to the last enqueued element (the tail), without removing it.
    ///     Returns a null reference (<see cref="Unsafe.IsNullRef{T}" />) when the ring buffer is empty.
    /// </summary>
    /// <returns>A reference to the last enqueued element, or a null reference when empty.</returns>
    [UnscopedRef]
    ref TElement PeekLast();

    /// <summary>
    ///     Attempts to enqueue <paramref name="item" /> at the tail.
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    /// <returns><c>true</c> if the item was enqueued; <c>false</c> if the ring buffer is full.</returns>
    bool TryEnqueue(TElement item);

    /// <summary>
    ///     Enqueues <paramref name="item" /> at the tail, overwriting the oldest element when full.
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    void EnqueueOverwrite(TElement item);

    /// <summary>
    ///     Attempts to dequeue the oldest element (the head).
    /// </summary>
    /// <param name="item">The dequeued element, or <c>default</c> when empty.</param>
    /// <returns><c>true</c> if an element was dequeued; <c>false</c> if the ring buffer is empty.</returns>
    bool TryDequeue([MaybeNullWhen(false)] out TElement item);

    /// <summary>
    ///     Removes all elements from the ring buffer. Reference-type elements are cleared to release them.
    /// </summary>
    void Clear();
}
