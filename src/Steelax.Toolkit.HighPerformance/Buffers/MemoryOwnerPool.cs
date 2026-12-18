using System.Buffers;
using System.Runtime.CompilerServices;
using Steelax.Toolkit.HighPerformance.Concurrency.Collections;

namespace Steelax.Toolkit.HighPerformance.Buffers;

/// <summary>
/// Factory (pool) that rents pooled buffers and recycles both the backing arrays, via a configurable
/// <see cref="ArrayPool{T}"/>, and the wrapper objects, via a fixed-budget lock-free stack
/// (see <see cref="AbaSafeStack{T}"/>).
/// <para>
/// Instance-based: each pipeline can own its pool with its own array pool, capacity and cache isolation.
/// Wrapper objects are created lazily up to the fixed budget; when all of them are in use,
/// <see cref="Allocate"/> falls back to a transient wrapper that is released to the GC instead of being
/// pooled. Rented wrappers must be disposed; disposal is idempotent and safe to call from any thread.
/// Factories should be long-lived (one per pipeline/stream): the wrapper budget is consumed on first use
/// and cannot be recovered after <see cref="Dispose"/>.
/// </para>
/// </summary>
[PublicAPI]
public sealed partial class MemoryOwnerPool<T> : IDisposable
{
    /// <summary>The default number of pre-created wrapper objects per factory.</summary>
    public const int DefaultCapacity = 256;

    private readonly ArrayPool<T> _arrayPool;
    private readonly CapacityStrategy _capacityStrategy;
    private readonly AbaSafeStack<MemoryOwner> _wrappers;

    /// <summary>Default factory backed by <see cref="ArrayPool{T}.Shared"/>.</summary>
    public static MemoryOwnerPool<T> Shared { get; } = new();

    /// <summary>
    /// Creates a factory backed by <paramref name="arrayPool"/> with a fixed budget of
    /// <paramref name="capacity"/> wrapper objects (created lazily on first use), reporting buffer
    /// lengths according to <paramref name="capacityStrategy"/>. The budget must cover the peak number
    /// of concurrently outstanding wrappers; wrappers beyond it are transient and go to the GC.
    /// </summary>
    public MemoryOwnerPool(
        ArrayPool<T> arrayPool,
        int capacity = DefaultCapacity,
        CapacityStrategy capacityStrategy = CapacityStrategy.Exact)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _arrayPool = arrayPool;
        _capacityStrategy = capacityStrategy;
        _wrappers = new AbaSafeStack<MemoryOwner>(capacity);
    }

    /// <inheritdoc/>
    public MemoryOwnerPool(int capacity = DefaultCapacity, CapacityStrategy capacityStrategy = CapacityStrategy.Exact) : this(ArrayPool<T>.Shared, capacity, capacityStrategy)
    {
    }

    /// <summary>
    /// Rents a buffer of at least <paramref name="size"/> elements. The backing array may be larger than requested —
    /// use the wrapper's <see cref="MemoryOwner.Span"/>/<see cref="MemoryOwner.Memory"/>/<see cref="MemoryOwner.Length"/>
    /// instead of the raw array length. With <see cref="CapacityStrategy.Exact"/> the wrapper exposes exactly
    /// <paramref name="size"/> elements; with <see cref="CapacityStrategy.Fill"/> it exposes the full pooled
    /// array length. When <typeparamref name="T"/> contains references, the array is cleared when it is
    /// returned to the pool.
    /// </summary>
    public MemoryOwner Allocate(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);

        var owner = RentWrapperOnly();

        var array = size == 0 ? [] : _arrayPool.Rent(size);
        var length = _capacityStrategy == CapacityStrategy.Fill ? array.Length : size;
        owner.Configure(this, _arrayPool, 0, length, array);
        return owner;
    }

    /// <summary>
    /// Drops the fixed wrapper budget. Must be called only when no wrappers are rented and no producers
    /// are active (shutdown); the pool cannot recover its budget afterwards.
    /// </summary>
    public void Dispose() => _wrappers.Clear();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private MemoryOwner RentWrapperOnly()
    {
        // Step 1: take a recycled wrapper from the stack, or a fresh slot up to the budget
        var item = _wrappers.Pop(out var slotIndex);

        // The budget is exhausted — allocate a transient fallback (slot -1 -> GC)
        if (slotIndex == -1)
        {
            return new MemoryOwner(this);
        }

        // A returned wrapper is reused as is
        if (item is not null)
        {
            return item;
        }

        // A fresh slot: create a wrapper bound to it
        return new MemoryOwner(this) { PoolSlotIndex = slotIndex };
    }

    private void ReturnWrapper(MemoryOwner owner)
    {
        Interlocked.Increment(ref owner.Version);

        // Return the wrapper to its slot. Transient wrappers (PoolSlotIndex == -1) fall outside the
        // budget and are dropped to the GC inside Push.
        _wrappers.Push(owner, owner.PoolSlotIndex);
    }
}

/// <summary>
/// Controls the length reported by the rented wrapper when the pooled array is larger than requested.
/// </summary>
[PublicAPI]
public enum CapacityStrategy
{
    /// <summary>The wrapper exposes exactly the requested size.</summary>
    Exact = 0,

    /// <summary>The wrapper exposes the full pooled array length, which may be larger than requested.</summary>
    Fill = 1,
}
