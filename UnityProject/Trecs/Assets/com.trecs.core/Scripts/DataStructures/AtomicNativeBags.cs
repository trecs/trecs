using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs.LowLevel.Unsafe;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal unsafe struct AtomicNativeBags : IDisposable
    {
        readonly int _threadsCount;

        [NoAlias]
        [NativeDisableUnsafePtrRestriction]
        NativeBag* _data;

        readonly AllocatorManager.AllocatorHandle _allocator;

        public AtomicNativeBags(int threadsCount, AllocatorManager.AllocatorHandle allocator)
        {
            _threadsCount = threadsCount;
            _allocator = allocator;
            _data = null;
        }

        public readonly int ThreadSlotCount => _threadsCount;

        public static AtomicNativeBags Create(AllocatorManager.AllocatorHandle allocator)
        {
            var result = new AtomicNativeBags(
                threadsCount: JobsUtility.MaxJobThreadCount + 1,
                allocator
            );

            var bufferSize = Unsafe.SizeOf<NativeBag>();
            var bufferCount = result._threadsCount;
            var allocationSize = bufferSize * bufferCount;

            var ptr = (byte*)UnsafeUtility.Malloc(allocationSize, 16, allocator.ToAllocator);
            UnsafeUtility.MemClear(ptr, allocationSize);

            for (int i = 0; i < bufferCount; i++)
            {
                var bufferPtr = (NativeBag*)(ptr + bufferSize * i);
                var buffer = NativeBag.Create(allocator);
                Unsafe.Write(bufferPtr, buffer);
            }

            result._data = (NativeBag*)ptr;
            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ref NativeBag GetBag(int index)
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (_data == null)
                throw new InvalidOperationException("using invalid AtomicNativeBags");
#endif

            return ref Unsafe.AsRef<NativeBag>(Unsafe.Add<NativeBag>(_data, index));
        }

        public void Dispose()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (_data == null)
                throw new InvalidOperationException("using invalid AtomicNativeBags");
#endif

            for (int i = 0; i < _threadsCount; i++)
            {
                GetBag(i).Dispose();
            }
            UnsafeUtility.Free(_data, _allocator.ToAllocator);
            _data = null;
        }

        public void Clear()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (_data == null)
                throw new InvalidOperationException("using invalid AtomicNativeBags");
#endif

            for (int i = 0; i < _threadsCount; i++)
            {
                GetBag(i).Clear();
            }
        }
    }
}
