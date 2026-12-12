using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="NativeHeapPtr{T}"/>.
    /// <see cref="Alloc{T}(WorldAccessor, in T, string, int)"/> allocates persistent snapshotted
    /// state; <see cref="AllocInput{T}(WorldAccessor, in T)"/> allocates input-frame state freed
    /// automatically when the input frame is trimmed.
    /// </summary>
    public static class NativeHeapPtr
    {
        public static unsafe NativeHeapPtr<T> Alloc<T>(
            WorldAccessor world,
            in T value,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            var concurrent = world.ToConcurrent();
            concurrent.AssertCanMutateHeap();
            var resolver = concurrent.ChunkStoreResolver;
            ref var heap = ref resolver.MutableHeap;
            var handle = heap.Alloc(
                UnsafeUtility.SizeOf<T>(),
                UnsafeUtility.AlignOf<T>(),
                TypeId<NativeHeapPtr<T>>.Value.Value,
                out var address
            );
            heap.RecordSite(handle, concurrent.AccessorId);
            UnsafeUtility.WriteArrayElement(address.ToPointer(), 0, value);
            NativeHeap.RecordCallerInCSharp(world, handle, callerFile, callerLine);
            return new NativeHeapPtr<T>(handle);
        }

        public static NativeHeapPtr<T> Alloc<T>(
            WorldAccessor world,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged => Alloc<T>(world, default, callerFile, callerLine);

        public static NativeHeapPtr<T> AllocInput<T>(WorldAccessor world, in T value)
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeUniqueHeap.Alloc<T>(world.FixedFrame, in value);
        }

        public static NativeHeapPtr<T> AllocInput<T>(WorldAccessor world)
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeUniqueHeap.Alloc<T>(world.FixedFrame);
        }

        internal static unsafe NativeHeapPtr<T> Alloc<T>(
            NativeHeap chunkStore,
            in T value,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            var handle = chunkStore.Alloc(
                UnsafeUtility.SizeOf<T>(),
                UnsafeUtility.AlignOf<T>(),
                TypeId<NativeHeapPtr<T>>.Value.Value,
                out var address,
                callerFile,
                callerLine
            );
            UnsafeUtility.WriteArrayElement(address.ToPointer(), 0, value);
            return new NativeHeapPtr<T>(handle);
        }

        /// <summary>
        /// Takes ownership of an existing native allocation without copying.
        /// </summary>
        public static NativeHeapPtr<T> AllocTakingOwnership<T>(
            WorldAccessor world,
            NativeBlobAllocation alloc,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            world.AssertCanMutateHeap();
            return AllocTakingOwnership<T>(
                world.NativeUniqueChunkStore,
                alloc,
                callerFile,
                callerLine
            );
        }

        internal static NativeHeapPtr<T> AllocTakingOwnership<T>(
            NativeHeap chunkStore,
            NativeBlobAllocation alloc,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            CheckPointer(alloc.Ptr);
            var handle = chunkStore.AllocExternal(
                alloc.Ptr,
                alloc.AllocSize,
                alloc.Alignment,
                TypeId<NativeHeapPtr<T>>.Value.Value,
                callerFile,
                callerLine
            );
            return new NativeHeapPtr<T>(handle);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckPointer(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                throw new InvalidOperationException("AllocTakingOwnership: null pointer");
        }
    }

    /// <summary>
    /// Exclusive-ownership pointer to a mutable unmanaged heap allocation. Burst-compatible.
    /// Persistent allocations (<see cref="NativeHeapPtr.Alloc{T}(WorldAccessor, in T, string, int)"/>)
    /// are snapshotted with world state and must be disposed explicitly; input allocations
    /// (<see cref="NativeHeapPtr.AllocInput{T}(WorldAccessor, in T)"/>) are read-only and freed
    /// automatically when the input frame is trimmed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public readonly unsafe struct NativeHeapPtr<T> : IEquatable<NativeHeapPtr<T>>
        where T : unmanaged
    {
        public readonly PtrHandle Handle;

        internal NativeHeapPtr(PtrHandle handle)
        {
            Handle = handle;
        }

        public readonly bool IsNull
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Handle.IsNull;
        }

        public readonly void Dispose(WorldAccessor world)
        {
            var concurrent = world.ToConcurrent();
            concurrent.AssertCanMutateHeap();
            CheckNotNull();
            CheckNotInput();
            var resolver = concurrent.ChunkStoreResolver;
            AssertPersistentTypeHash(resolver.ResolveEntry(Handle).TypeHash);
            resolver.MutableHeap.Free(Handle);
        }

        internal readonly void Dispose(NativeHeap chunkStore)
        {
            CheckNotNull();
            CheckNotInput();
            var entry = chunkStore.ResolveEntry(Handle);
            AssertPersistentTypeHash(entry.TypeHash);
            chunkStore.Free(Handle);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckNotNull()
        {
            if (Handle.Value == 0)
                throw new InvalidOperationException("The NativeHeapPtr is null");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckNotInput()
        {
            if (Handle.IsInput)
                throw new InvalidOperationException(
                    "Input-allocated NativeHeapPtr is read-only and freed automatically on frame trim"
                );
        }

        internal readonly ref readonly T Read(in InputNativeUniqueResolver resolver) =>
            ref UnsafeUtility.AsRef<T>(resolver.Resolve<T>(Handle));

        /// <summary>Opens a read view on any thread (Burst or C#).</summary>
        public readonly NativeUniqueRead<T> Read(in ConcurrentWorld world)
        {
            if (Handle.IsInput)
            {
                var ptr = world.InputUniqueResolver.Resolve<T>(Handle);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new NativeUniqueRead<T>(
                    ptr,
                    slot: null,
                    capturedGeneration: 0,
                    safety: default
                );
#else
                return new NativeUniqueRead<T>(ptr, slot: null, capturedGeneration: 0);
#endif
            }
            return Read(world.ChunkStoreResolver);
        }

        internal readonly NativeUniqueWrite<T> Write(in ConcurrentWorld world)
        {
            world.AssertCanMutateHeap();
            CheckNotInput();
            return WriteInternal(world.ChunkStoreResolver);
        }

        /// <summary>Burst-compatible read view for persistent allocations.</summary>
        public readonly unsafe NativeUniqueRead<T> Read(in NativeHeapResolver resolver)
        {
            CheckNotInput();
            var entry = resolver.ResolveEntryWithSlotPtr(Handle, out var slot);
            AssertPersistentTypeHash(entry.TypeHash);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeUniqueRead<T>(
                entry.Address.ToPointer(),
                slot,
                entry.Generation,
                entry.Safety
            );
#else
            return new NativeUniqueRead<T>(entry.Address.ToPointer(), slot, entry.Generation);
#endif
        }

        internal readonly NativeUniqueWrite<T> Write(in NativeHeapResolver resolver)
        {
            resolver.AssertCanMutateHeap();
            CheckNotInput();
            return WriteInternal(resolver);
        }

        readonly unsafe NativeUniqueWrite<T> WriteInternal(in NativeHeapResolver resolver)
        {
            var entry = resolver.ResolveEntryWithSlotPtr(Handle, out var slot);
            AssertPersistentTypeHash(entry.TypeHash);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeUniqueWrite<T>(
                entry.Address.ToPointer(),
                slot,
                entry.Generation,
                entry.Safety
            );
#else
            return new NativeUniqueWrite<T>(entry.Address.ToPointer(), slot, entry.Generation);
#endif
        }

        readonly void AssertPersistentTypeHash(int storedHash)
        {
            HeapChecks.CheckTypeHash(
                Handle.Value,
                storedHash,
                TypeId<NativeHeapPtr<T>>.Value.Value
            );
        }

        public readonly bool Equals(NativeHeapPtr<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is NativeHeapPtr<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(NativeHeapPtr<T> left, NativeHeapPtr<T> right) =>
            left.Equals(right);

        public static bool operator !=(NativeHeapPtr<T> left, NativeHeapPtr<T> right) =>
            !left.Equals(right);
    }

    public static class NativeHeapPtrExtensions
    {
        public static NativeUniqueWrite<T> Write<T>(
            this ref NativeHeapPtr<T> ptr,
            in ConcurrentWorld world
        )
            where T : unmanaged => ptr.Write(in world);

        public static NativeUniqueWrite<T> Write<T>(
            this ref NativeHeapPtr<T> ptr,
            in NativeHeapResolver resolver
        )
            where T : unmanaged => ptr.Write(in resolver);
    }
}
