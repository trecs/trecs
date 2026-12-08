using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;
using Unity.Mathematics;

namespace Trecs
{
    /// <summary>
    /// Lower-level pinning pointer for a native (unmanaged) blob in <see cref="BlobCache"/>.
    /// Resolves to a <c>ref T</c> for direct access. Most game code should use
    /// <see cref="NativeSharedPtr{T}"/> via
    /// <see cref="NativeSharedPtr.Alloc{T}(WorldAccessor, BlobId, in T)"/> — that adds the
    /// ECS-side refcount layer (and Burst-resolvable lookup) on top of the cache. Reach
    /// for <see cref="NativeBlobPtr{T}"/> directly when you need to pin blob bytes
    /// outside the ECS refcount lifetime — for example, async preload from a non-ECS
    /// subsystem.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public readonly struct NativeBlobPtr<T> : IEquatable<NativeBlobPtr<T>>, IBlobPtr
        where T : unmanaged
    {
        public readonly PtrHandle Handle;
        public readonly BlobId BlobId;

        public NativeBlobPtr(PtrHandle handle, BlobId blobId)
        {
            Handle = handle;
            BlobId = blobId;
        }

        public static readonly NativeBlobPtr<T> Null = default;

        public readonly bool IsNull
        {
            get { return Handle.IsNull && BlobId == default; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T Get(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                blobCache.ContainsHandle(Handle),
                "Attempted to Get from a disposed NativeBlobPtr"
            );
            return ref blobCache.GetNativeBlobRef<T>(BlobId, updateAccessTime: false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetPtr(BlobCache blobCache, out IntPtr ptr)
        {
            if (IsNull || !blobCache.ContainsHandle(Handle))
            {
                ptr = IntPtr.Zero;
                return false;
            }
            return blobCache.TryGetNativeBlobPtr<T>(BlobId, out ptr, updateAccessTime: false);
        }

        public bool CanGet(BlobCache blobCache)
        {
            if (IsNull)
                return false;
            return blobCache.ContainsHandle(Handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NativeBlobPtr<T> Clone(BlobCache blobCache)
        {
            if (IsNull)
                return Null;
            var newHandle = blobCache.CreateHandle(BlobId);
            return new NativeBlobPtr<T>(newHandle, BlobId);
        }

        public void WarmUp(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                blobCache.ContainsHandle(Handle),
                "Attempted to WarmUp from a disposed NativeBlobPtr"
            );
            blobCache.WarmUpBlob(BlobId);
        }

        public BlobLoadingState GetLoadingState(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                blobCache.ContainsHandle(Handle),
                "Attempted to GetLoadingState from a disposed NativeBlobPtr"
            );
            return blobCache.GetBlobLoadingState(BlobId);
        }

        public readonly void Dispose(BlobCache blobCache)
        {
            TrecsAssert.That(!IsNull);
            blobCache.DisposeHandle(Handle);
        }

        public bool Equals(NativeBlobPtr<T> other)
        {
            return Handle.Equals(other.Handle) && BlobId.Equals(other.BlobId);
        }

        public override bool Equals(object obj)
        {
            return obj is NativeBlobPtr<T> other && Equals(other);
        }

        public override int GetHashCode()
        {
            return unchecked((int)math.hash(new int2(Handle.GetHashCode(), BlobId.GetHashCode())));
        }
    }
}
