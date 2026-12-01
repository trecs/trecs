using System;
using System.ComponentModel;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// A managed byte array pinned for jobs, seen through a <see cref="NativeArray{T}"/> with its own
    /// safety handle, so jobs that use it get bounds checks and dependency checks.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct PinnedBytes : IDisposable
    {
        readonly ulong _gcHandle;
        NativeArray<byte> _array;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        readonly AtomicSafetyHandle _safety;
#endif

        public unsafe PinnedBytes(byte[] bytes, int length)
        {
            TrecsAssert.That(
                length >= 0 && length <= bytes.Length,
                "PinnedBytes: length {0} outside the array",
                length
            );
            var ptr = UnsafeUtility.PinGCArrayAndGetDataAddress(bytes, out _gcHandle);
            _array = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<byte>(
                ptr,
                length,
                Allocator.None
            );
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _safety = AtomicSafetyHandle.Create();
            NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref _array, _safety);
#endif
        }

        public NativeArray<byte> Array => _array;

        /// <summary>Once every job that uses <see cref="Array"/> has completed.</summary>
        public void Dispose()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            AtomicSafetyHandle.Release(_safety);
#endif
            UnsafeUtility.ReleaseGCObject(_gcHandle);
        }
    }
}
