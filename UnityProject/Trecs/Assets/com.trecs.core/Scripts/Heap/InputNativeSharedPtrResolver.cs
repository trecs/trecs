using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal readonly struct InputNativeSharedHeapEntry
    {
        public readonly int TypeHash;
        public readonly IntPtr Ptr;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        public readonly AtomicSafetyHandle Safety;

        public InputNativeSharedHeapEntry(int typeHash, IntPtr ptr, AtomicSafetyHandle safety)
        {
            TypeHash = typeHash;
            Ptr = ptr;
            Safety = safety;
        }
#else
        public InputNativeSharedHeapEntry(int typeHash, IntPtr ptr)
        {
            TypeHash = typeHash;
            Ptr = ptr;
        }
#endif
    }

    /// <summary>
    /// Burst-compatible resolver for input-scoped <see cref="NativeBlobRef{T}"/> lookups inside jobs.
    /// Wraps a <see cref="NativeHashMap{BlobId,InputNativeSharedHeapEntry}"/> populated during
    /// the input phase. Safe without a pending queue because input allocations and job reads
    /// occur in non-overlapping phases.
    /// </summary>
    public readonly struct InputNativeSharedPtrResolver
    {
        [Unity.Collections.ReadOnly]
        readonly NativeHashMap<PtrHandle, InputNativeSharedHeapEntry> _entries;

        internal InputNativeSharedPtrResolver(
            NativeHashMap<PtrHandle, InputNativeSharedHeapEntry> entries
        )
        {
            _entries = entries;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal InputNativeSharedHeapEntry ResolveEntry<T>(PtrHandle handle)
            where T : unmanaged
        {
            CheckNotNull(handle);

            bool found = _entries.TryGetValue(handle, out var entry);
            if (!found)
                ThrowNotFound(handle.Value, TypeId<T>.Value.Value);

            HeapChecks.CheckTypeHash(handle.Value, entry.TypeHash, TypeId<T>.Value.Value);

            return entry;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckNotNull(PtrHandle handle)
        {
            if (handle.IsNull)
                throw new InvalidOperationException("Cannot resolve a null NativeBlobRef handle");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowNotFound(long handle, int typeHash) =>
            throw new InvalidOperationException(
                $"InputNativeSharedPtrResolver could not resolve handle {handle} for type hash {typeHash}."
            );
    }
}
