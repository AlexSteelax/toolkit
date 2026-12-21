using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Collections;
using Celerity.Hashing;

namespace Steelax.Toolkit.HighPerformance;

/// <summary>
/// Provides marshaling helpers that expose the values of a
/// <see cref="SwissDictionary{TKey, TValue, THasher}"/> as <see langword="ref"/> so they
/// can be read and written in place, without a copy, mirroring
/// <see cref="System.Runtime.InteropServices.CollectionsMarshal"/> for the BCL
/// <see cref="Dictionary{TKey, TValue}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Reads reach into the dictionary's private state through
/// <see cref="UnsafeAccessorAttribute"/> accessors — no reflection, no boxing, and the
/// accessors themselves inline into the call site. The returned references point directly
/// into the dictionary's value array (or, for the out-of-band <c>default(TKey)</c> entry,
/// at its dedicated slot), so struct values can be mutated in place and stored in place.
/// Adding a missing entry delegates to the dictionary's public indexer, so the insert path
/// keeps exactly the same resize / tombstone / version bookkeeping as a regular write.
/// </para>
/// <para>
/// The references stay valid until the next structural mutation of the dictionary
/// (<c>Add</c>/<c>TryAdd</c>/<c>Remove</c>/<c>Clear</c>, or a resize that rehashes the
/// table). Re-fetch the reference after such an operation instead of holding one across it.
/// The dictionary is intended for a single writer; do not call these helpers concurrently
/// with a mutating operation.
/// </para>
/// </remarks>
[PublicAPI]
public static class CelerityCollectionsMarshal
{
    /// <param name="dictionary">The dictionary to read from.</param>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TValue">The type of the values.</typeparam>
    /// <typeparam name="THasher">The hasher used by the dictionary.</typeparam>
    extension<TKey, TValue, THasher>(SwissDictionary<TKey, TValue, THasher> dictionary) where THasher : struct, IHashProvider<TKey>
    {
        /// <summary>
        /// Gets a <see langword="ref"/> to the value associated with <paramref name="key"/>, or
        /// a null reference if the key is not present.
        /// </summary>
        /// <param name="key">The key whose value is retrieved.</param>
        /// <returns>
        /// A <see langword="ref"/> to the value if <paramref name="key"/> is present; otherwise
        /// <see cref="Unsafe.NullRef{T}"/>. The caller must check the reference with
        /// <see cref="Unsafe.IsNullRef{T}"/> before dereferencing it.
        /// </returns>
        /// <remarks>
        /// Writing through the returned reference mutates the stored value in place without
        /// re-hashing or structural change, so active enumerators stay valid (matching the
        /// indexer overwrite semantics). The reference becomes stale after any structural
        /// mutation of the dictionary.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref TValue? GetValueRefOrNullRef(TKey key)
        {
            ArgumentNullException.ThrowIfNull(dictionary);

            if (Accessors<TKey, TValue, THasher>.IsDefaultKey(dictionary, key))
                return ref Accessors<TKey, TValue, THasher>.GetHasDefaultKey(dictionary)
                    ? ref Accessors<TKey, TValue, THasher>.GetDefaultKeyValue(dictionary)
                    : ref Unsafe.NullRef<TValue?>();

            int slot = Accessors<TKey, TValue, THasher>.Find(dictionary, key, Accessors<TKey, TValue, THasher>.GetHasher(dictionary).Hash(key));
            if (slot < 0)
                return ref Unsafe.NullRef<TValue?>();

            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Accessors<TKey, TValue, THasher>.GetValues(dictionary)), (nint)(uint)slot);
        }

        /// <summary>
        /// Gets a <see langword="ref"/> to the value associated with <paramref name="key"/>,
        /// adding the key with a <see langword="default"/> value if it is not yet present.
        /// </summary>
        /// <param name="key">The key whose value is retrieved or created.</param>
        /// <param name="exists">
        /// When this method returns, <see langword="true"/> if <paramref name="key"/> was already
        /// present; otherwise <see langword="false"/> when the entry was just added.
        /// </param>
        /// <returns>
        /// A <see langword="ref"/> to the value: the existing one when <paramref name="key"/> is
        /// present, or a newly added <see langword="default"/> slot when it is not. The returned
        /// reference is never a null reference.
        /// </returns>
        /// <remarks>
        /// When the entry is absent, it is inserted through the public indexer before the
        /// reference is fetched, so the reference always points at the entry's final location
        /// (a resize may replace the value array during the insert). Writing through the returned
        /// reference stores the value without a second probe.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref TValue? GetValueRefOrAddDefault(TKey key, out bool exists)
        {
            ArgumentNullException.ThrowIfNull(dictionary);

            if (Accessors<TKey, TValue, THasher>.IsDefaultKey(dictionary, key))
            {
                if (Accessors<TKey, TValue, THasher>.GetHasDefaultKey(dictionary))
                {
                    exists = true;
                    return ref Accessors<TKey, TValue, THasher>.GetDefaultKeyValue(dictionary);
                }

                exists = false;
                dictionary[key] = default!;
                return ref Accessors<TKey, TValue, THasher>.GetDefaultKeyValue(dictionary);
            }

            int hash = Accessors<TKey, TValue, THasher>.GetHasher(dictionary).Hash(key);
            int slot = Accessors<TKey, TValue, THasher>.Find(dictionary, key, hash);
            if (slot >= 0)
            {
                exists = true;
                return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Accessors<TKey, TValue, THasher>.GetValues(dictionary)), (nint)(uint)slot);
            }

            exists = false;
            dictionary[key] = default!;
            slot = Accessors<TKey, TValue, THasher>.Find(dictionary, key, hash);
            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Accessors<TKey, TValue, THasher>.GetValues(dictionary)), (nint)(uint)slot);
        }
    }

    // Unsafe accessors into the private state of SwissDictionary used by the indexer.
    // The generic parameters of the owning type must be declared on the *containing*
    // class, not on the accessor method itself (UnsafeAccessor signature rule), hence the
    // nested generic class.
    private static class Accessors<TKey, TValue, THasher>
        where THasher : struct, IHashProvider<TKey>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_values")]
        public static extern ref TValue?[] GetValues(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_controls")]
        public static extern ref sbyte[] GetControls(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_keys")]
        public static extern ref TKey?[] GetKeys(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_hasDefaultKey")]
        public static extern ref bool GetHasDefaultKey(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_defaultKeyValue")]
        public static extern ref TValue? GetDefaultKeyValue(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_hasher")]
        public static extern ref THasher GetHasher(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_count")]
        public static extern ref int GetCount(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
        public static extern ref int GetVersion(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_growthLeft")]
        public static extern ref int GetGrowthLeft(SwissDictionary<TKey, TValue, THasher> dictionary);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "IsDefaultKey")]
        public static extern bool IsDefaultKey(SwissDictionary<TKey, TValue, THasher> dictionary, TKey key);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Find")]
        public static extern int Find(SwissDictionary<TKey, TValue, THasher> dictionary, TKey key, int hash);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ProbeForInsert")]
        public static extern void ProbeForInsert(SwissDictionary<TKey, TValue, THasher> dictionary, TKey key, int hash, out int slot, out bool existing);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InsertAbsent")]
        public static extern void InsertAbsent(SwissDictionary<TKey, TValue, THasher> dictionary, TKey key, TValue? value, int hash, int slot);
    }
}
