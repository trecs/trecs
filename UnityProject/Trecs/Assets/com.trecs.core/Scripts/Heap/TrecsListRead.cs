using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    /// <summary>
    /// Burst-safe read-only view over a <see cref="TrecsList{T}"/>. Many readers may hold it
    /// at once; a concurrent <see cref="TrecsListWrite{T}"/> is rejected at
    /// <c>Schedule</c>. Reaches the block through the allocation's side-table entry on every
    /// access, so it sees a grow by a write view on the main thread.
    /// </summary>
    [NativeContainer]
    [NativeContainerIsReadOnly]
    public readonly unsafe struct TrecsListRead<T>
        where T : unmanaged
    {
        [NativeDisableUnsafePtrRestriction]
        readonly NativeHeapEntry* _slot;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        readonly AtomicSafetyHandle m_Safety;

        static readonly SharedStatic<int> s_staticSafetyId = SharedStatic<int>.GetOrCreate<
            TrecsListRead<T>
        >();

        internal TrecsListRead(NativeHeapEntry* slot, AtomicSafetyHandle safety)
        {
            _slot = slot;
            m_Safety = safety;
            CollectionHelper.SetStaticSafetyId<TrecsListRead<T>>(
                ref m_Safety,
                ref s_staticSafetyId.Data
            );
        }
#else
        internal TrecsListRead(NativeHeapEntry* slot)
        {
            _slot = slot;
        }
#endif

        TrecsListHeader* Header
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                AtomicSafetyHandle.CheckReadAndThrow(m_Safety);
#endif
                return (TrecsListHeader*)_slot->Address.ToPointer();
            }
        }

        public int Count
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Header->Count;
        }

        public int Capacity
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Header->Capacity;
        }

        public ref readonly T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var header = Header;
                TrecsDebugAssert.That(
                    (uint)index < (uint)header->Count,
                    "TrecsListRead index {0} out of range (Count={1})",
                    index,
                    header->Count
                );
                return ref TrecsListLayout<T>.Data(header)[index];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TrecsListReadEnumerator<T> GetEnumerator() => new TrecsListReadEnumerator<T>(this);
    }

    public struct TrecsListReadEnumerator<T>
        where T : unmanaged
    {
        TrecsListRead<T> _view;
        int _index;

        public TrecsListReadEnumerator(TrecsListRead<T> view)
        {
            _view = view;
            _index = -1;
        }

        public ref readonly T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _view[_index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            _index++;
            return _index < _view.Count;
        }
    }
}
