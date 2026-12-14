using System.Runtime.CompilerServices;
using Steelax.Toolkit.HighPerformance.Primitives;

namespace Steelax.Toolkit.HighPerformance.Tests.Primitives;

/// <summary>
///     Tests for the single-slot <see cref="SingleSlot{TElement}"/>: enqueue/dequeue state, the overwrite
///     mode, head/tail peek references, forward indexing and clearing.
/// </summary>
public sealed class SingleSlotTests
{
    [Fact]
    public void Capacity_IsOne()
    {
        Assert.Equal(1, new SingleSlot<int>().Capacity);
    }

    [Fact]
    public void TryEnqueue_Full_ReturnsFalse()
    {
        var slot = new SingleSlot<int>();

        Assert.True(slot.TryEnqueue(1));
        Assert.False(slot.TryEnqueue(2));
        Assert.Equal(1, slot.Count);
        Assert.False(slot.IsEmpty);
    }

    [Fact]
    public void TryDequeue_ReturnsStoredValue()
    {
        var slot = new SingleSlot<int>();
        slot.TryEnqueue(42);

        Assert.True(slot.TryDequeue(out var value));
        Assert.Equal(42, value);
        Assert.Equal(0, slot.Count);
        Assert.True(slot.IsEmpty);
    }

    [Fact]
    public void TryDequeue_Empty_ReturnsFalse()
    {
        var slot = new SingleSlot<int>();

        Assert.False(slot.TryDequeue(out var value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void EnqueueOverwrite_ReplacesValue()
    {
        var slot = new SingleSlot<int>();

        slot.EnqueueOverwrite(1);
        slot.EnqueueOverwrite(2);

        Assert.Equal(1, slot.Count);
        Assert.True(slot.TryDequeue(out var value));
        Assert.Equal(2, value);
    }

    [Fact]
    public void Peek_ReturnsValue_WithoutRemoving()
    {
        var slot = new SingleSlot<int>();
        slot.TryEnqueue(7);

        ref var head = ref slot.Peek();
        Assert.False(Unsafe.IsNullRef(ref head));
        Assert.Equal(7, head);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void Peek_Empty_ReturnsNullRef()
    {
        var slot = new SingleSlot<int>();

        ref var head = ref slot.Peek();
        Assert.True(Unsafe.IsNullRef(ref head));
    }

    [Fact]
    public void PeekLast_EqualsPeek()
    {
        var slot = new SingleSlot<int>();
        slot.TryEnqueue(5);

        ref var last = ref slot.PeekLast();
        Assert.False(Unsafe.IsNullRef(ref last));
        Assert.Equal(5, last);
    }

    [Fact]
    public void Indexer_ReturnsStoredValue()
    {
        var slot = new SingleSlot<int>();
        slot.TryEnqueue(10);

        ref var value = ref slot[0];
        Assert.Equal(10, value);

        value = 20;
        Assert.Equal(20, slot[0]);
    }

    [Fact]
    public void Indexer_OutOfRange_Throws()
    {
        var slot = new SingleSlot<int>();

        Assert.Throws<ArgumentOutOfRangeException>(() => slot[0]);
    }

    [Fact]
    public void Clear_Empties()
    {
        var slot = new SingleSlot<int>();
        slot.TryEnqueue(1);

        slot.Clear();

        Assert.True(slot.IsEmpty);
        Assert.Equal(0, slot.Count);
        Assert.False(slot.TryDequeue(out _));
    }
}
