using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="NativeBlobRef{T}"/> across World, Input, and
    /// <see cref="BlobCache"/> scopes.
    /// </summary>
    public static class NativeBlobRef
    {
        // ─── World scope ─────────────────────────────────────────

        public static NativeBlobRef<T> Alloc<T>(WorldAccessor world, BlobId blobId, in T value)
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            return world.NativeSharedHeap.CreateBlob<T>(blobId, in value);
        }

        public static NativeBlobRef<T> Acquire<T>(WorldAccessor world, BlobId blobId)
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            return world.NativeSharedHeap.GetBlob<T>(blobId);
        }

        public static bool TryGet<T>(WorldAccessor world, BlobId blobId, out NativeBlobRef<T> ptr)
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            return world.NativeSharedHeap.TryGetBlob<T>(blobId, out ptr);
        }

        public static NativeBlobRef<T> AllocTakingOwnership<T>(
            WorldAccessor world,
            BlobId blobId,
            NativeBlobAllocation alloc
        )
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            return world.NativeSharedHeap.CreateBlobTakingOwnership<T>(blobId, alloc);
        }

        public static NativeBlobRef<T> GetOrAlloc<T>(
            WorldAccessor world,
            BlobId blobId,
            Func<T> factory
        )
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            if (world.NativeSharedHeap.TryGetBlob<T>(blobId, out var ptr))
            {
                return ptr;
            }
            return world.NativeSharedHeap.CreateBlob<T>(blobId, factory());
        }

        public static NativeBlobRef<T> GetOrAllocTakingOwnership<T>(
            WorldAccessor world,
            BlobId blobId,
            Func<NativeBlobAllocation> factory
        )
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            if (world.NativeSharedHeap.TryGetBlob<T>(blobId, out var ptr))
            {
                return ptr;
            }
            return world.NativeSharedHeap.CreateBlobTakingOwnership<T>(blobId, factory());
        }

        // ─── Input scope ─────────────────────────────────────────

        public static NativeBlobRef<T> AllocInput<T>(WorldAccessor world, BlobId blobId, in T value)
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeSharedHeap.Alloc<T>(world.FixedFrame, blobId, in value);
        }

        public static NativeBlobRef<T> AcquireInput<T>(WorldAccessor world, BlobId blobId)
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeSharedHeap.Acquire<T>(world.FixedFrame, blobId);
        }

        public static bool TryGetInput<T>(
            WorldAccessor world,
            BlobId blobId,
            out NativeBlobRef<T> ptr
        )
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeSharedHeap.TryAcquire<T>(world.FixedFrame, blobId, out ptr);
        }

        // ─── BlobCache scope (outside a World) ───────────────────

        public static NativeBlobRef<T> Alloc<T>(BlobCache blobCache, BlobId blobId, in T value)
            where T : unmanaged => blobCache.AllocNativeBlob<T>(blobId, in value);

        public static NativeBlobRef<T> AllocTakingOwnership<T>(
            BlobCache blobCache,
            BlobId blobId,
            NativeBlobAllocation alloc
        )
            where T : unmanaged => blobCache.AllocNativeBlobTakingOwnership<T>(blobId, alloc);

        public static NativeBlobRef<T> Acquire<T>(BlobCache blobCache, BlobId blobId)
            where T : unmanaged => blobCache.AcquireNativeBlobRef<T>(blobId);

        public static bool TryGet<T>(BlobCache blobCache, BlobId blobId, out NativeBlobRef<T> ptr)
            where T : unmanaged => blobCache.TryAcquireNativeBlobRef<T>(blobId, out ptr);
    }

    /// <summary>
    /// 4-byte reference-counted handle to a shared unmanaged blob in <see cref="BlobCache"/>.
    /// Burst-compatible. <typeparamref name="T"/> must be a <c>readonly struct</c> (enforced by
    /// TRECS124). Supports World, Input, and direct <see cref="BlobCache"/> scopes encoded in the
    /// top 2 bits of <see cref="Handle"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly unsafe struct NativeBlobRef<T> : IEquatable<NativeBlobRef<T>>
        where T : unmanaged
    {
        public readonly PtrHandle Handle;

        internal NativeBlobRef(uint handle)
        {
            Handle = new PtrHandle(handle);
        }

        internal NativeBlobRef(PtrHandle handle)
        {
            Handle = handle;
        }

        public readonly bool IsNull
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Handle.IsNull;
        }

        // ─── World / Input operations ────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly NativeBlobRef<T> Clone(WorldAccessor world)
        {
            world.AssertCanMutateHeap();
            if (IsNull)
                return default;
            CheckWorldScope();
            bool found = world.NativeSharedHeap.TryClone<T>(Handle.Value, out var result);
            TrecsAssert.That(found, "Failed to clone NativeBlobRef with handle {0}", Handle);
            return result;
        }

        /// <summary>Opens a Burst-compatible read view for World or Input handles.</summary>
        public readonly NativeSharedRead<T> Read(in ConcurrentWorld world)
        {
            if (Handle.IsInput)
            {
                var inputEntry = world.InputSharedPtrResolver.ResolveEntry<T>(Handle);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new NativeSharedRead<T>(
                    inputEntry.Ptr.ToPointer(),
                    slot: null,
                    capturedGeneration: 0,
                    inputEntry.Safety
                );
#else
                return new NativeSharedRead<T>(
                    inputEntry.Ptr.ToPointer(),
                    slot: null,
                    capturedGeneration: 0
                );
#endif
            }

            CheckWorldScope();
            var entry = world.SharedPtrResolver.ResolveEntryWithSlotPtr<T>(
                Handle.Value,
                out var slotPtr
            );
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeSharedRead<T>(
                entry.Address.ToPointer(),
                slotPtr,
                entry.Generation,
                entry.Safety
            );
#else
            return new NativeSharedRead<T>(entry.Address.ToPointer(), slotPtr, entry.Generation);
#endif
        }

        public readonly void Dispose(WorldAccessor world)
        {
            world.AssertCanMutateHeap();
            CheckWorldScope();
            world.NativeSharedHeap.DecrementRef(Handle.Value);
        }

        public readonly BlobId GetBlobId(WorldAccessor world)
        {
            TrecsAssert.That(!IsNull);
            if (Handle.IsInput)
            {
                return world.InputNativeSharedHeap.GetBlobId(Handle);
            }
            CheckWorldScope();
            return world.NativeSharedHeap.GetBlobId(Handle.Value);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckWorldScope()
        {
            if (!Handle.IsWorld)
                throw new InvalidOperationException(
                    "NativeBlobRef handle is not World-scoped (null, BlobCache, or AllocInput)"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckCacheScope()
        {
            if (!Handle.IsCache)
                throw new InvalidOperationException(
                    "NativeBlobRef handle is not BlobCache-scoped (allocated via WorldAccessor)"
                );
        }

        public readonly bool Equals(NativeBlobRef<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is NativeBlobRef<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(NativeBlobRef<T> left, NativeBlobRef<T> right) =>
            left.Equals(right);

        public static bool operator !=(NativeBlobRef<T> left, NativeBlobRef<T> right) =>
            !left.Equals(right);
    }

    /// <summary>
    /// Managed <see cref="BlobCache"/> operations for cache-scoped <see cref="NativeBlobRef{T}"/>
    /// handles. Kept as extensions so <see cref="NativeBlobRef{T}"/> itself carries no managed
    /// method signatures across Burst direct-call boundaries.
    /// </summary>
    public static class NativeBlobRefCacheExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref T Get<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            TrecsAssert.That(!blob.IsNull);
            blob.CheckCacheScope();
            TrecsAssert.That(
                blobCache.TryGetBlobId(blob.Handle, out var blobId),
                "Attempted to Get from a disposed NativeBlobRef"
            );
            return ref blobCache.GetNativeBlobRef<T>(blobId, updateAccessTime: false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetPtr<T>(
            this NativeBlobRef<T> blob,
            BlobCache blobCache,
            out IntPtr ptr
        )
            where T : unmanaged
        {
            if (
                blob.IsNull
                || !blob.Handle.IsCache
                || !blobCache.TryGetBlobId(blob.Handle, out var blobId)
            )
            {
                ptr = IntPtr.Zero;
                return false;
            }
            return blobCache.TryGetNativeBlobPtr<T>(blobId, out ptr, updateAccessTime: false);
        }

        public static bool CanGet<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            if (blob.IsNull || !blob.Handle.IsCache)
                return false;
            return blobCache.ContainsHandle(blob.Handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static NativeBlobRef<T> Clone<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            if (blob.IsNull)
                return default;
            blob.CheckCacheScope();
            TrecsAssert.That(
                blobCache.TryGetBlobId(blob.Handle, out var blobId),
                "Attempted to Clone a disposed NativeBlobRef"
            );
            return new NativeBlobRef<T>(blobCache.CreateHandle(blobId));
        }

        public static BlobId GetBlobId<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            TrecsAssert.That(!blob.IsNull);
            blob.CheckCacheScope();
            TrecsAssert.That(
                blobCache.TryGetBlobId(blob.Handle, out var blobId),
                "Attempted to GetBlobId from a disposed NativeBlobRef"
            );
            return blobId;
        }

        public static void WarmUp<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            TrecsAssert.That(!blob.IsNull);
            blob.CheckCacheScope();
            TrecsAssert.That(
                blobCache.TryGetBlobId(blob.Handle, out var blobId),
                "Attempted to WarmUp from a disposed NativeBlobRef"
            );
            blobCache.WarmUpBlob(blobId);
        }

        public static BlobLoadingState GetLoadingState<T>(
            this NativeBlobRef<T> blob,
            BlobCache blobCache
        )
            where T : unmanaged
        {
            TrecsAssert.That(!blob.IsNull);
            blob.CheckCacheScope();
            TrecsAssert.That(
                blobCache.TryGetBlobId(blob.Handle, out var blobId),
                "Attempted to GetLoadingState from a disposed NativeBlobRef"
            );
            return blobCache.GetBlobLoadingState(blobId);
        }

        public static void Dispose<T>(this NativeBlobRef<T> blob, BlobCache blobCache)
            where T : unmanaged
        {
            TrecsAssert.That(!blob.IsNull);
            blob.CheckCacheScope();
            blobCache.DisposeHandle(blob.Handle);
        }
    }
}
