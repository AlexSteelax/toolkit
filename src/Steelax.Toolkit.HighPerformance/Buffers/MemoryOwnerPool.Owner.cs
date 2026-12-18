using System.Buffers;
using System.Runtime.CompilerServices;

namespace Steelax.Toolkit.HighPerformance.Buffers;

public sealed partial class MemoryOwnerPool<T>
{
    /// <summary>
    /// Pooled wrapper returned by <see cref="Allocate"/>. It is a reference type, so all copies in a
    /// pipeline share one state: <see cref="Dispose"/> is idempotent and safe to call from any place and
    /// any thread. Using <see cref="Span"/>, <see cref="Memory"/> or the indexer after disposal throws.
    /// Holding a span or memory past <see cref="Dispose"/> is undefined behavior.
    /// </summary>
    [PublicAPI]
    public sealed partial class MemoryOwner : IMemoryOwner<T>, IReadOnlyList<T>
    {
        private MemoryOwnerPool<T> _factory;
        private ArrayPool<T> _arrayPool;
        private int _start;
        private int _length;
        private T[]? _array;
        internal int Version;
        internal int PoolSlotIndex = -1;

        internal MemoryOwner(MemoryOwnerPool<T> factory)
        {
            _factory = factory;
            _arrayPool = factory._arrayPool;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Configure(MemoryOwnerPool<T> factory, ArrayPool<T> arrayPool, int start, int length, T[] array)
        {
            _factory = factory;
            _arrayPool = arrayPool;
            _start = start;
            _length = length;
            Volatile.Write(ref _array, array);
        }

        /// <summary>
        /// The number of usable elements in the rented buffer.
        /// </summary>
        public int Length
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _length;
        }

        int IReadOnlyCollection<T>.Count => _length;

        /// <summary>
        /// Gets the element at <paramref name="index"/> within the rented segment.
        /// </summary>
        public T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var array = Volatile.Read(ref _array);
                if (array is null) ThrowObjectDisposedException();
                return (uint)index >= (uint)_length ? throw new ArgumentOutOfRangeException(nameof(index)) : array[_start + index];
            }
        }

        /// <summary>
        /// The rented segment. Must not be used after this owner is disposed.
        /// </summary>
        public Memory<T> Memory
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var array = Volatile.Read(ref _array);
                if (array is null) ThrowObjectDisposedException();
                return new Memory<T>(array, _start, _length);
            }
        }

        /// <summary>
        /// The rented segment. Must not be used after this owner is disposed.
        /// </summary>
        public Span<T> Span
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var array = Volatile.Read(ref _array);
                if (array is null) ThrowObjectDisposedException();
                return array.AsSpan(_start, _length);
            }
        }

        /// <summary>
        /// Returns the underlying <see cref="ArraySegment{T}"/> over the rented segment. Use only when
        /// interop requires the raw array; prefer <see cref="Span"/> or <see cref="Memory"/>.
        /// </summary>
        public ArraySegment<T> DangerousGetArray()
        {
            var array = Volatile.Read(ref _array);
            if (array is null) ThrowObjectDisposedException();
            return new ArraySegment<T>(array, _start, _length);
        }

        /// <summary>
        /// Transfers the backing array into a new owner (take semantics): this instance becomes disposed —
        /// further <see cref="Dispose"/> is a no-op, further use or <see cref="Slice"/> throws.
        /// </summary>
        public MemoryOwner Slice(int start, int length)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)_length);
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)(_length - start));

            var array = Interlocked.Exchange(ref _array, null);
            if (array is null) ThrowObjectDisposedException();

            var factory = _factory;
            var arrayPool = _arrayPool;
            var newStart = _start + start;

            // Rent the new owner BEFORE recycling the source: otherwise RentWrapperOnly could return
            // the very same object, breaking the take semantics. This way Slice always yields a new
            // instance while the source stays disposed (_array == null)
            var sliced = factory.RentWrapperOnly();
            sliced.Configure(factory, arrayPool, newStart, length, array);

            factory.ReturnWrapper(this);
            return sliced;
        }

        /// <summary>
        /// Slices the view in place without re-wrapping or recycling the owner: the same instance stays
        /// rented and only its <c>start</c>/<c>length</c> are adjusted. Bounds are relative to the current
        /// <see cref="Length"/>.
        /// <para>
        /// <b>Unsafe:</b> must be called only while the owner has not been handed out — no shared
        /// <see cref="Span"/>/<see cref="Memory"/>, no active enumerators and no concurrent use. The
        /// caller remains the sole owner; in-flight enumerators are invalidated.
        /// </para>
        /// </summary>
        public void DangerousSlice(int start, int length)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)_length);
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)(_length - start));

            if (Volatile.Read(ref _array) is null) ThrowObjectDisposedException();

            // Invalidate any in-flight enumerator of this owner
            Interlocked.Increment(ref Version);

            _start += start;
            _length = length;
        }

        /// <summary>
        /// Returns the backing array to its pool and recycles the wrapper. Idempotent: a second
        /// <see cref="Dispose"/> of the same owner is a no-op, and the returned array is never handed
        /// back to the pool twice. When <typeparamref name="T"/> contains references, the array is
        /// cleared before reuse.
        /// <para>
        /// Note: two threads disposing the <i>same</i> owner concurrently are safe only while the owner
        /// is not re-rented between the two calls. If another thread re-rents the wrapper in between,
        /// the second dispose targets the re-rented buffer — this is not supported (see the owner's
        /// single-owner contract).
        /// </para>
        /// </summary>
        public void Dispose()
        {
            var array = Interlocked.Exchange(ref _array, null);
            if (array is null)
                return;

            if (!ReferenceEquals(array, Array.Empty<T>()))
            {
                _arrayPool.Return(array, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
            }

            _factory.ReturnWrapper(this);
        }
    }
}
