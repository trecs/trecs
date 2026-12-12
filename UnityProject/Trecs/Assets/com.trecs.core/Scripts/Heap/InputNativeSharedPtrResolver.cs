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
    /// Burst-compatible resolver for <see cref="InputNativeSharedPtr{T}"/> lookups inside jobs.
    /// Wraps a <see cref="NativeHashMap{BlobId,InputNativeSharedHeapEntry}"/> populated during
    /// the input phase. Safe without a pending queue because input allocations and job reads
    /// occur in non-overlapping phases.
    /// </summary>
    public readonly struct InputNativeSharedPtrResolver
    {
        [Unity.Collections.ReadOnly]
        readonly NativeHashMap<BlobId, InputNativeSharedHeapEntry> _entries;

        internal InputNativeSharedPtrResolver(
            NativeHashMap<BlobId, InputNativeSharedHeapEntry> entries
        )
        {
            _entries = entries;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal InputNativeSharedHeapEntry ResolveEntry<T>(BlobId blobId)
            where T : unmanaged
        {
            CheckNotNull(blobId);

            bool found = _entries.TryGetValue(blobId, out var entry);
            if (!found)
                ThrowNotFound(blobId.Value, TypeId<T>.Value.Value);

            HeapChecks.CheckTypeHash(blobId.Value, entry.TypeHash, TypeId<T>.Value.Value);

            return entry;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckNotNull(BlobId blobId)
        {
            if (blobId.IsNull)
                throw new InvalidOperationException("Cannot resolve a null blob id");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowNotFound(long blob, int typeHash) =>
            throw new InvalidOperationException(
                $"InputNativeSharedPtrResolver could not resolve blob {blob} for type hash {typeHash}."
            );
    }
}
