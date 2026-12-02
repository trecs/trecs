using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class ComponentArray<TValue> : IComponentArray<TValue>
        where TValue : unmanaged, IEntityComponent
    {
        NativeList<TValue> _values;

        // _values as pointer and length, past the list's safety checks: refreshed on every resize.
        NativeBuffer<TValue> _buffer;
        int _count;
        int _version;

        public ComponentArray(int size)
        {
            _values = new NativeList<TValue>(size, Allocator.Persistent);
            Resize(size, NativeArrayOptions.ClearMemory);
            _count = 0;
        }

        public int Count
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _count;
        }

        public Type ComponentType => typeof(TValue);

        public int Version
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NativeBuffer<TValue> GetValues(out int count)
        {
            count = _count;
            return _buffer;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref TValue GetValueAtIndexByRef(int index)
        {
            unsafe
            {
                return ref UnsafeUtility.ArrayElementAsRef<TValue>(_values.GetUnsafePtr(), index);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Add(in TValue entityComponent)
        {
            var index = _count;

            if (_count >= _values.Length)
            {
                Resize((int)((_count + 1) * 1.5f), NativeArrayOptions.UninitializedMemory);
            }

            unsafe
            {
                UnsafeUtility.ArrayElementAsRef<TValue>(_values.GetUnsafePtr(), _count) =
                    entityComponent;
            }
            _count++;
            Changed();

            return index;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IComponentArray Create()
        {
            return new ComponentArray<TValue>(1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Clear()
        {
            _count = 0;
            Changed();
        }

        // Shares the list: a resize through it leaves the cached buffer stale until AdoptRawValues.
        internal NativeList<TValue> RawValues => _values;

        // After a resize through RawValues: the list's Length is the count, and the list may have moved.
        internal void AdoptRawValues()
        {
            _buffer = NativeBuffer<TValue>.FromNativeList(_values);
            _count = _values.Length;
            Changed();
        }

        public int ElementSize
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => UnsafeUtility.SizeOf<TValue>();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe void* GetUnsafePtr()
        {
            return _values.GetUnsafePtr();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetCount(int count)
        {
            _count = count;
            Changed();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int size)
        {
            if (size > _values.Length)
            {
                Resize(size, NativeArrayOptions.UninitializedMemory);
                Changed();
            }
        }

        public void ResetToDefaultValuesWithCount(int count)
        {
            Resize(count, NativeArrayOptions.UninitializedMemory);
            _count = count;
            Changed();
            if (count > 0)
            {
                unsafe
                {
                    UnsafeUtility.MemClear(
                        _values.GetUnsafePtr(),
                        UnsafeUtility.SizeOf<TValue>() * count
                    );
                }
            }
        }

        void Resize(int size, NativeArrayOptions options)
        {
            _values.Resize(size, options);
            _buffer = NativeBuffer<TValue>.FromNativeList(_values);
        }

        void Changed()
        {
            _version++;
            ComponentArrayChanges.Count++;
        }

        public void Dispose()
        {
            _values.Dispose();
            _buffer = default;
            _count = 0;
            Changed();

            GC.SuppressFinalize(this);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntitiesToDictionary(IComponentArray toDictionary, GroupIndex groupId)
        {
            if (_count == 0)
            {
                return;
            }

            var toDic = (ComponentArray<TValue>)toDictionary;
            var newCount = toDic._count + _count;
            toDic.EnsureCapacity(newCount);

            unsafe
            {
                var elementSize = UnsafeUtility.SizeOf<TValue>();
                UnsafeUtility.MemCpy(
                    (byte*)toDic._values.GetUnsafePtr() + toDic._count * elementSize,
                    _values.GetUnsafeReadOnlyPtr(),
                    _count * elementSize
                );
            }

            toDic._count = newCount;
            toDic.Changed();
        }
    }

    /// <summary>
    /// Counts changes to any component array of any world, so a cache over many arrays can tell
    /// in one compare that none of them changed. Main thread only, like the changes.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class ComponentArrayChanges
    {
        internal static int Count;
    }
}
