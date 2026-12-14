using Steelax.Toolkit.HighPerformance.Primitives;

namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

/// <summary>
///     Tests for <see cref="RingBuffer{TElement}"/>: FIFO enqueue/dequeue with wrap-around, the
///     overwrite mode, head/tail peek references (including in-place overwrite of the tail), forward indexing and
///     clearing.
/// </summary>
public static partial class RingBufferTests
{
    internal static RingBuffer<int> Create(int capacity) => new(capacity);
}