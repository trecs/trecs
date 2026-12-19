using System;
using Trecs.Internal;

namespace Trecs
{
    internal class EcsHeapAllocator : IDisposable
    {
        readonly UniqueHeap _uniqueHeap;
        readonly SharedHeap _sharedHeap;
        readonly NativeSharedHeap _nativeSharedHeap;
        readonly NativeHeap _nativeUniqueChunkStore;
        readonly InputNativeUniqueHeap _inputNativeUniqueHeap;
        readonly InputNativeSharedHeap _inputNativeSharedHeap;
        readonly InputSharedHeap _inputSharedHeap;
        readonly InputUniqueHeap _inputUniqueHeap;

        bool _isDisposed;

        public EcsHeapAllocator(
            UniqueHeap uniqueHeap,
            SharedHeap sharedHeap,
            NativeSharedHeap nativeSharedHeap,
            NativeHeap nativeUniqueChunkStore,
            InputNativeUniqueHeap inputNativeUniqueHeap,
            InputNativeSharedHeap inputNativeSharedHeap,
            InputSharedHeap inputSharedHeap,
            InputUniqueHeap inputUniqueHeap
        )
        {
            _uniqueHeap = uniqueHeap;
            _sharedHeap = sharedHeap;
            _nativeSharedHeap = nativeSharedHeap;
            _nativeUniqueChunkStore = nativeUniqueChunkStore;
            _inputNativeUniqueHeap = inputNativeUniqueHeap;
            _inputNativeSharedHeap = inputNativeSharedHeap;
            _inputSharedHeap = inputSharedHeap;
            _inputUniqueHeap = inputUniqueHeap;
        }

        internal UniqueHeap UniqueHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _uniqueHeap;
            }
        }

        internal NativeSharedHeap NativeSharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _nativeSharedHeap;
            }
        }

        internal SharedHeap SharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _sharedHeap;
            }
        }

        internal InputNativeUniqueHeap InputNativeUniqueHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _inputNativeUniqueHeap;
            }
        }

        internal InputNativeSharedHeap InputNativeSharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _inputNativeSharedHeap;
            }
        }

        internal InputSharedHeap InputSharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _inputSharedHeap;
            }
        }

        internal InputUniqueHeap InputUniqueHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _inputUniqueHeap;
            }
        }

        /// <summary>
        /// Shared paged-slab store backing persistent <see cref="NativeHeapPtr{T}"/>,
        /// <see cref="TrecsList{T}"/>, <see cref="TrecsArray{T}"/>, and <see cref="TrecsDictionary{TKey, TValue}"/> allocations. Input-allocated unmanaged
        /// data lives in <see cref="InputNativeUniqueHeap"/>'s own per-frame
        /// arenas (not this store).
        /// </summary>
        internal NativeHeap NativeUniqueChunkStore
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _nativeUniqueChunkStore;
            }
        }

        internal ref NativeHeapResolver NativeHeapResolver
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return ref _nativeUniqueChunkStore.Resolver;
            }
        }

        public void Dispose()
        {
            TrecsAssert.That(!_isDisposed);
            _isDisposed = true;

            _nativeSharedHeap.Dispose();
            _nativeUniqueChunkStore.Dispose();
            _sharedHeap.Dispose();
            _uniqueHeap.Dispose();
            _inputNativeUniqueHeap.Dispose();
            _inputNativeSharedHeap.Dispose();
            _inputSharedHeap.Dispose();
            _inputUniqueHeap.Dispose();
        }

        /////////

        internal bool TryAllocNativeShared<T>(BlobId blobId, out NativeBlobRef<T> ptr)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            return _nativeSharedHeap.TryGetBlob<T>(blobId, out ptr);
        }

        internal NativeBlobRef<T> AllocNativeShared<T>(BlobId blobId)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            return _nativeSharedHeap.GetBlob<T>(blobId);
        }

        internal NativeBlobRef<T> AllocNativeShared<T>(BlobId blobId, in T blob)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            return _nativeSharedHeap.CreateBlob<T>(blobId, in blob);
        }

        internal BlobRef<T> AllocShared<T>(BlobId blobId, T blob)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            return _sharedHeap.CreateBlob<T>(blobId, blob);
        }

        internal bool TryAllocShared<T>(BlobId blobId, out BlobRef<T> ptr)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            return _sharedHeap.TryGetBlob<T>(blobId, out ptr);
        }

        internal BlobRef<T> AllocShared<T>(BlobId blobId)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            return _sharedHeap.GetBlob<T>(blobId);
        }

        internal ObjectRef<T> AllocUnique<T>()
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            return _uniqueHeap.AllocUnique<T>();
        }

        internal ObjectRef<T> AllocUnique<T>(T value)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            return _uniqueHeap.AllocUnique<T>(value);
        }

        internal NativeBlobRef<T> AllocNativeSharedTakingOwnership<T>(
            BlobId blobId,
            NativeBlobAllocation alloc
        )
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            return _nativeSharedHeap.CreateBlobTakingOwnership<T>(blobId, alloc);
        }
    }
}
