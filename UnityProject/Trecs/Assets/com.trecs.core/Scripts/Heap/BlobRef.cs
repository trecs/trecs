using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="BlobRef{T}"/> across World, Input, and
    /// <see cref="BlobCache"/> scopes.
    /// </summary>
    public static class BlobRef
    {
        // ─── World scope ─────────────────────────────────────────

        public static BlobRef<T> Alloc<T>(WorldAccessor world, BlobId blobId, T value)
            where T : class
        {
            world.AssertCanMutateHeap();
            return world.SharedHeap.CreateBlob<T>(blobId, value);
        }

        public static BlobRef<T> Acquire<T>(WorldAccessor world, BlobId blobId)
            where T : class
        {
            world.AssertCanMutateHeap();
            return world.SharedHeap.GetBlob<T>(blobId);
        }

        public static bool TryGet<T>(WorldAccessor world, BlobId blobId, out BlobRef<T> ptr)
            where T : class
        {
            world.AssertCanMutateHeap();
            return world.SharedHeap.TryGetBlob<T>(blobId, out ptr);
        }

        public static BlobRef<T> GetOrAlloc<T>(WorldAccessor world, BlobId blobId, Func<T> factory)
            where T : class
        {
            world.AssertCanMutateHeap();
            if (world.SharedHeap.TryGetBlob<T>(blobId, out var ptr))
            {
                return ptr;
            }
            return world.SharedHeap.CreateBlob<T>(blobId, factory());
        }

        // ─── Input scope ─────────────────────────────────────────

        public static BlobRef<T> AllocInput<T>(WorldAccessor world, BlobId blobId, T value)
            where T : class
        {
            world.AssertCanAddInputsHeap();
            return world.InputSharedHeap.Alloc<T>(world.FixedFrame, blobId, value);
        }

        public static BlobRef<T> AcquireInput<T>(WorldAccessor world, BlobId blobId)
            where T : class
        {
            world.AssertCanAddInputsHeap();
            return world.InputSharedHeap.Acquire<T>(world.FixedFrame, blobId);
        }

        public static bool TryGetInput<T>(WorldAccessor world, BlobId blobId, out BlobRef<T> ptr)
            where T : class
        {
            world.AssertCanAddInputsHeap();
            return world.InputSharedHeap.TryAcquire<T>(world.FixedFrame, blobId, out ptr);
        }

        // ─── BlobCache scope (outside a World) ───────────────────

        public static BlobRef<T> Alloc<T>(BlobCache blobCache, BlobId blobId, T value)
            where T : class => blobCache.AllocManagedBlob<T>(blobId, value);

        public static BlobRef<T> Acquire<T>(BlobCache blobCache, BlobId blobId)
            where T : class => blobCache.AcquireBlobRef<T>(blobId);

        public static bool TryGet<T>(BlobCache blobCache, BlobId blobId, out BlobRef<T> ptr)
            where T : class => blobCache.TryAcquireBlobRef<T>(blobId, out ptr);
    }

    /// <summary>
    /// 4-byte reference-counted handle to a shared managed (class) blob in <see cref="BlobCache"/>.
    /// <typeparamref name="T"/> must carry <see cref="ImmutableAttribute"/> (enforced by TRECS125).
    /// Supports World, Input, and direct <see cref="BlobCache"/> scopes encoded in the top 2 bits
    /// of <see cref="Handle"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct BlobRef<T> : IEquatable<BlobRef<T>>, IBlobPtr
        where T : class
    {
        public readonly PtrHandle Handle;

        public static readonly BlobRef<T> Null = default;

        internal BlobRef(PtrHandle handle)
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
        public readonly T Get(WorldAccessor world)
        {
            TrecsAssert.That(!IsNull, "Cannot Get on a null BlobRef");
            if (Handle.IsInput)
            {
                return world.InputSharedHeap.GetBlob<T>(Handle);
            }

            TrecsAssert.That(
                Handle.IsWorld,
                "BlobRef handle is not World-scoped (allocated via BlobCache)"
            );
            return world.SharedHeap.GetBlob<T>(Handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool TryGet(WorldAccessor world, out T value)
        {
            if (IsNull)
            {
                value = null;
                return false;
            }

            if (Handle.IsInput)
            {
                return world.InputSharedHeap.TryGetBlob<T>(Handle, out value);
            }

            if (!Handle.IsWorld)
            {
                value = null;
                return false;
            }
            return world.SharedHeap.TryGetBlob<T>(Handle, out value);
        }

        public readonly bool CanGet(WorldAccessor world)
        {
            if (IsNull)
                return false;
            if (Handle.IsInput)
                return world.InputSharedHeap.CanGetBlob<T>(Handle);
            if (!Handle.IsWorld)
                return false;
            return world.SharedHeap.CanGetBlob(Handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly BlobRef<T> Clone(WorldAccessor world)
        {
            world.AssertCanMutateHeap();
            if (IsNull)
                return default;
            TrecsAssert.That(
                Handle.IsWorld,
                "BlobRef.Clone(WorldAccessor) requires a World-scoped handle"
            );
            bool found = world.SharedHeap.TryClone<T>(Handle, out var result);
            TrecsAssert.That(found, "Failed to clone BlobRef with handle {0}", Handle);
            return result;
        }

        public readonly BlobId GetBlobId(WorldAccessor world)
        {
            TrecsAssert.That(!IsNull);
            if (Handle.IsInput)
            {
                return world.InputSharedHeap.GetBlobId(Handle);
            }
            TrecsAssert.That(
                Handle.IsWorld,
                "BlobRef.GetBlobId(WorldAccessor) requires a World-scoped or Input-scoped handle"
            );
            return world.SharedHeap.GetBlobId(Handle);
        }

        public readonly void Dispose(WorldAccessor world)
        {
            world.AssertCanMutateHeap();
            TrecsAssert.That(
                Handle.IsWorld,
                "BlobRef.Dispose(WorldAccessor) requires a World-scoped handle"
            );
            world.SharedHeap.DisposeHandle(Handle);
        }

        // ─── BlobCache operations (Cache scope) ──────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly T Get(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.Get(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to Get from a disposed BlobRef"
            );
            return blobCache.GetManagedBlob<T>(blobId, updateAccessTime: false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool TryGet(BlobCache blobCache, out T value)
        {
            if (IsNull || !Handle.IsCache || !blobCache.TryGetBlobId(Handle, out var blobId))
            {
                value = null;
                return false;
            }
            return blobCache.TryGetManagedBlob<T>(blobId, out value, updateAccessTime: false);
        }

        public readonly bool CanGet(BlobCache blobCache)
        {
            if (IsNull || !Handle.IsCache)
                return false;
            return blobCache.ContainsHandle(Handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly BlobRef<T> Clone(BlobCache blobCache)
        {
            if (IsNull)
                return Null;
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.Clone(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to Clone a disposed BlobRef"
            );
            return new BlobRef<T>(blobCache.CreateHandle(blobId));
        }

        public readonly BlobId GetBlobId(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.GetBlobId(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to GetBlobId from a disposed BlobRef"
            );
            return blobId;
        }

        public readonly void WarmUp(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.WarmUp(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to WarmUp from a disposed BlobRef"
            );
            blobCache.WarmUpBlob(blobId);
        }

        public readonly BlobLoadingState GetLoadingState(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.GetLoadingState(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to GetLoadingState from a disposed BlobRef"
            );
            return blobCache.GetBlobLoadingState(blobId);
        }

        public readonly void Dispose(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.Dispose(BlobCache) requires a Cache-scoped handle"
            );
            blobCache.DisposeHandle(Handle);
        }

        public readonly BlobRef<TTarget> Cast<TTarget>(BlobCache blobCache)
            where TTarget : class
        {
            if (IsNull)
                return BlobRef<TTarget>.Null;
            TrecsAssert.That(
                Handle.IsCache,
                "BlobRef.Cast(BlobCache) requires a Cache-scoped handle"
            );
            TrecsAssert.That(
                blobCache.TryGetBlobId(Handle, out var blobId),
                "Attempted to Cast from a disposed BlobRef"
            );
            TrecsAssert.That(
                blobCache.ContainsManagedBlob<TTarget>(blobId, updateAccessTime: false),
                "Cannot cast BlobRef<{0}> to BlobRef<{1}> for blob {2}",
                typeof(T),
                typeof(TTarget),
                blobId
            );
            return new BlobRef<TTarget>(Handle);
        }

        public readonly bool Equals(BlobRef<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is BlobRef<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(BlobRef<T> left, BlobRef<T> right) => left.Equals(right);

        public static bool operator !=(BlobRef<T> left, BlobRef<T> right) => !left.Equals(right);
    }
}
