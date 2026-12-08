using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// NativeBuffer is a low-level pointer + length view over an unmanaged array.
    /// It is the unsafe core that the public <c>NativeComponentBufferRead/Write&lt;T&gt;</c> wrapper
    /// types layer their atomic safety handles on top of.
    /// <para>
    /// NativeBuffer holds a raw pointer behind <c>[NativeDisableUnsafePtrRestriction]</c>, so
    /// Unity's job-reflection walker treats it as opaque — it does NOT traverse into any
    /// underlying <c>NativeList&lt;T&gt;</c>'s atomic safety handle. This is what allows two
    /// jobs to touch component buffers for disjoint groups without false-positive conflicts.
    /// </para>
    /// <para>
    /// Lifetime: NativeBuffer is a temporary view. The underlying storage must remain valid
    /// (not resized, not freed) for the duration of the buffer's use. Trecs guarantees this
    /// by only handing out NativeBuffers in contexts (like job execution) where structural
    /// changes are deferred to phase boundaries.
    /// </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly unsafe struct NativeBuffer<T>
        where T : unmanaged
    {
        [NativeDisableUnsafePtrRestriction]
        readonly T* _data;
        readonly int _length;

        public static NativeBuffer<T> FromNativeList(NativeList<T> list)
        {
            return new NativeBuffer<T>((T*)NativeListUnsafeUtility.GetUnsafePtr(list), list.Length);
        }

        public NativeBuffer(T* data, int length)
        {
            _data = data;
            _length = length;
        }

        public bool IsCreated
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _data != null;
        }

        public void Clear()
        {
            UnsafeUtility.MemClear(_data, (long)_length * UnsafeUtility.SizeOf<T>());
        }

        /// <summary>The same items as another type. Its length still counts the items of this one.</summary>
        internal NativeBuffer<TOther> Reinterpret<TOther>()
            where TOther : unmanaged => new((TOther*)_data, _length);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetRawPointer(out int length)
        {
            length = _length;
            return _data;
        }

        public int Length
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref readonly T IndexAsReadOnly(int index)
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (index < 0 || index >= _length)
            {
                throw new IndexOutOfRangeException(
                    $"NativeBuffer - out of bound access: index {index} - length {Length}"
                );
            }
#endif

            return ref UnsafeUtility.ArrayElementAsRef<T>(_data, index);
        }

        public ref T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                if (index < 0 || index >= _length)
                {
                    throw new IndexOutOfRangeException(
                        $"NativeBuffer - out of bound access: index {index} - length {Length}"
                    );
                }
#endif

                return ref UnsafeUtility.ArrayElementAsRef<T>(_data, index);
            }
        }
    }
}
