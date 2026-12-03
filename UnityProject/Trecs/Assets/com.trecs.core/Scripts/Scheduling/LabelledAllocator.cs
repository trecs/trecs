using System;
using AOT;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    /// <summary>What Trecs allocates, by its label in the Memory Profiler.</summary>
    [NoAutoStaticsCleanup]
    internal static class TrecsMemory
    {
        internal static readonly MemoryLabel Scheduling = new(
            "Trecs",
            "Job scheduling",
            Allocator.Persistent
        );
    }

    /// <summary>
    /// Allocates under a label. For Unity's containers, through an AllocatorHelper. One thread at a time.
    /// </summary>
    [BurstCompile]
    internal unsafe struct LabelledAllocator : AllocatorManager.IAllocator
    {
        AllocatorManager.AllocatorHandle _handle;
        MemoryLabel _label;
        int _blockCount;

        public AllocatorManager.TryFunction Function => Try;

        public AllocatorManager.AllocatorHandle Handle
        {
            get => _handle;
            set => _handle = value;
        }

        public Allocator ToAllocator => _handle.ToAllocator;

        public bool IsCustomAllocator => _handle.IsCustomAllocator;

        public bool IsAutoDispose => false;

        public void Initialize(in MemoryLabel label)
        {
            _label = label;
        }

        public void Dispose()
        {
            TrecsDebugAssert.That(
                _blockCount == 0,
                "A container was not disposed before its allocator"
            );
            _handle.Dispose();
        }

        public int Try(ref AllocatorManager.Block block)
        {
            var old = (void*)block.Range.Pointer;
            void* memory = null;
            if (block.Bytes > 0)
            {
                // Cache lines of its own: a job may read one container while this thread writes another.
                memory = UnsafeUtility.MallocTracked(
                    block.Bytes,
                    Math.Max(JobsUtility.CacheLineSize, block.Alignment),
                    _label,
                    callstacksToSkip: 0
                );
                if (memory == null)
                {
                    return AllocatorManager.kErrorBufferOverflow;
                }

                _blockCount++;
            }

            if (old != null)
            {
                UnsafeUtility.MemCpy(memory, old, Math.Min(block.AllocatedBytes, block.Bytes));
                UnsafeUtility.FreeTracked(old, _label);
                _blockCount--;
            }

            block.Range.Pointer = (IntPtr)memory;
            block.AllocatedItems = block.Range.Items;
            return AllocatorManager.kErrorNone;
        }

        [BurstCompile]
        [MonoPInvokeCallback(typeof(AllocatorManager.TryFunction))]
        static int Try(IntPtr allocator, ref AllocatorManager.Block block) =>
            ((LabelledAllocator*)allocator)->Try(ref block);
    }
}
