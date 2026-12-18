using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Steelax.Toolkit.HighPerformance.Buffers;

public sealed partial class MemoryOwnerPool<T>
{
    public sealed partial class MemoryOwner
    {
        /// <summary>
        /// Returns a non-allocating enumerator over the rented segment. Throws if the owner is disposed
        /// or recycled during enumeration.
        /// </summary>
        public Enumerator GetEnumerator() => new(this);
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>
        /// Non-allocating struct enumerator over the rented segment. When used through
        /// <see cref="IEnumerable{T}"/>/<see cref="IEnumerable"/> the struct is boxed once.
        /// </summary>
        [PublicAPI]
        public struct Enumerator : IEnumerator<T>
        {
            private readonly MemoryOwner _owner;
            private readonly int _version;
            private int _index;

            internal Enumerator(MemoryOwner owner)
            {
                _owner = owner;
                _version = Volatile.Read(ref owner.Version);
                _index = -1;
            }

            /// <summary>
            /// Advances to the next element. Throws if the owner was disposed or recycled.
            /// </summary>
            public bool MoveNext()
            {
                if (Volatile.Read(ref _owner.Version) != _version || Volatile.Read(ref _owner._array) is null)
                    ThrowObjectDisposedException();

                var next = _index + 1;
                
                if (next >= _owner._length)
                    return false;
                
                _index = next;
                return true;
            }

            /// <summary>
            /// Gets the current element by reference. Throws if accessed before <see cref="MoveNext"/>.
            /// </summary>
            public ref T Current
            {
                get
                {
                    if (_index < 0)
                        throw new InvalidOperationException("Enumeration has not started. Call MoveNext() first.");

                    var array = Volatile.Read(ref _owner._array);
                    if (Volatile.Read(ref _owner.Version) != _version || array is null)
                        ThrowObjectDisposedException();

                    return ref array[_owner._start + _index];
                }
            }

            T IEnumerator<T>.Current => Current;
            object? IEnumerator.Current => Current;
            void IEnumerator.Reset() => _index = -1;
            void IDisposable.Dispose() { }
        }

        [DoesNotReturn]
        private static void ThrowObjectDisposedException() =>
            throw new ObjectDisposedException(nameof(MemoryOwner), "The current buffer has already been disposed");
    }
}
