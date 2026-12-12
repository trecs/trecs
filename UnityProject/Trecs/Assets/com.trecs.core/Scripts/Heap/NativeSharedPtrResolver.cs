using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    [StructLayout(LayoutKind.Sequential)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal struct NativeSharedHeapSideTableEntry
    {
        public IntPtr Address;
        public int TypeHash;
        public byte Generation;
        public byte InUse;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        public AtomicSafetyHandle Safety;
#endif
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSharedHeapPayload
    {
        public BlobId BlobId;
        public int TypeHash;
        public byte Generation;
        public byte InUse;
        public int RefCount;
    }

    /// <summary>
    /// Burst-compatible resolver for <see cref="NativeSharedPtr{T}"/> lookups inside jobs.
    /// Uses a chunked side-table directory identical in structure to <see cref="NativeHeapResolver"/>,
    /// enabling main-thread allocations concurrent with job reads.
    /// </summary>
    public readonly unsafe struct NativeSharedPtrResolver
    {
        [NativeDisableContainerSafetyRestriction]
        readonly NativeArray<IntPtr> _chunkDirectory;

        internal NativeSharedPtrResolver(NativeArray<IntPtr> chunkDirectory)
        {
            _chunkDirectory = NativeHeapResolver.WithFreeSafety(chunkDirectory);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal NativeSharedHeapSideTableEntry ResolveEntry<T>(uint handle)
            where T : unmanaged
        {
            bool found = TryResolveEntry(handle, out var entry);
            if (!found)
                HeapChecks.ThrowNotResolved(handle);

            HeapChecks.CheckTypeHash(handle, entry.TypeHash, TypeId<T>.Value.Value);

            return entry;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryResolveEntry(uint handle, out NativeSharedHeapSideTableEntry entry)
        {
            if (handle == 0)
            {
                entry = default;
                return false;
            }

            DecodeHandle(handle, out var index, out var generation);

            var chunkIdx = (int)index >> NativeHeapResolver.ChunkSizeBits;
            if (chunkIdx >= _chunkDirectory.Length)
            {
                entry = default;
                return false;
            }

            var chunkPtr = (NativeSharedHeapSideTableEntry*)_chunkDirectory[chunkIdx].ToPointer();
            if (chunkPtr == null)
            {
                entry = default;
                return false;
            }

            entry = chunkPtr[(int)index & NativeHeapResolver.ChunkIndexMask];
            return entry.InUse == 1 && entry.Generation == generation;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal NativeSharedHeapSideTableEntry ResolveEntryWithSlotPtr<T>(
            uint handle,
            out NativeSharedHeapSideTableEntry* slotPtr
        )
            where T : unmanaged
        {
            bool found = TryResolveEntryWithSlotPtr(handle, out var entry, out slotPtr);
            if (!found)
                HeapChecks.ThrowNotResolved(handle);

            HeapChecks.CheckTypeHash(handle, entry.TypeHash, TypeId<T>.Value.Value);

            return entry;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryResolveEntryWithSlotPtr(
            uint handle,
            out NativeSharedHeapSideTableEntry entry,
            out NativeSharedHeapSideTableEntry* slotPtr
        )
        {
            if (handle == 0)
            {
                entry = default;
                slotPtr = null;
                return false;
            }

            DecodeHandle(handle, out var index, out var generation);

            var chunkIdx = (int)index >> NativeHeapResolver.ChunkSizeBits;
            if (chunkIdx >= _chunkDirectory.Length)
            {
                entry = default;
                slotPtr = null;
                return false;
            }

            var chunkPtr = (NativeSharedHeapSideTableEntry*)_chunkDirectory[chunkIdx].ToPointer();
            if (chunkPtr == null)
            {
                entry = default;
                slotPtr = null;
                return false;
            }

            slotPtr = chunkPtr + ((int)index & NativeHeapResolver.ChunkIndexMask);
            entry = *slotPtr;
            return entry.InUse == 1 && entry.Generation == generation;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void DecodeHandle(uint handle, out uint index, out byte generation)
        {
            index = handle & NativeHeapResolver.IndexMask;
            generation = (byte)(
                (handle >> NativeHeapResolver.GenerationShift) & NativeHeapResolver.GenerationMask
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint EncodeHandle(uint generation, uint index)
        {
            HeapChecks.CheckHandleParts(index, generation);
            return (generation << NativeHeapResolver.GenerationShift)
                | (index & NativeHeapResolver.IndexMask);
        }
    }
}
