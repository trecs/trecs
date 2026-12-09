using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Trecs.Internal
{
    /// <summary>
    /// Front of a <see cref="TrecsList{T}"/> block. Elements follow at
    /// <see cref="TrecsListLayout{T}.DataOffset"/>; the block moves when it grows.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct TrecsListHeader
    {
        public int Count;
        public int Capacity;
    }

    /// <summary>
    /// Block layout of a <see cref="TrecsList{T}"/>: header, then elements. Capacity fills
    /// the heap slot, so a block's size is always a slot size.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static unsafe class TrecsListLayout<T>
        where T : unmanaged
    {
        public static int DataOffset
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var align = UnsafeUtility.AlignOf<T>();
                return (sizeof(TrecsListHeader) + align - 1) & -align;
            }
        }

        public static int Alignment
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => math.max(UnsafeUtility.AlignOf<TrecsListHeader>(), UnsafeUtility.AlignOf<T>());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T* Data(TrecsListHeader* header) => (T*)((byte*)header + DataOffset);

        internal static int BlockSizeFor(int minCapacity)
        {
            var bytes = DataOffset + (long)minCapacity * sizeof(T);
            CheckBlockSize(bytes, minCapacity);
            return NativeHeapResolver.GetSlotByteSize((int)bytes, Alignment);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckBlockSize(long bytes, int minCapacity)
        {
            if (bytes > int.MaxValue)
                throw new InvalidOperationException(
                    $"TrecsList of {minCapacity} elements of {sizeof(T)} bytes exceeds int.MaxValue bytes"
                );
        }

        internal static int CapacityOf(int blockSize) => (blockSize - DataOffset) / sizeof(T);

        // Doubles the capacity, or takes minCapacity when doubling would pass int.MaxValue bytes.
        static int GrowBlockSize(int capacity, int minCapacity)
        {
            var doubled = math.max((long)minCapacity, 2L * capacity);
            var fits = DataOffset + doubled * sizeof(T) <= int.MaxValue;
            return BlockSizeFor(fits ? (int)doubled : minCapacity);
        }

        static int LiveBytes(TrecsListHeader* header) => DataOffset + header->Count * sizeof(T);

        internal static void InsertNoResize(TrecsListHeader* header, int index, in T value)
        {
            var count = header->Count;
            CollectionChecks.CheckInsertIndex(index, count);
            CollectionChecks.CheckNotFull(count, header->Capacity);
            // `value` may reference an element the move shifts.
            var copy = value;
            var data = Data(header);
            UnsafeUtility.MemMove(
                data + index + 1,
                data + index,
                (long)(count - index) * sizeof(T)
            );
            data[index] = copy;
            header->Count = count + 1;
        }

        internal static TrecsListHeader* Grow(
            NativeHeap heap,
            PtrHandle handle,
            TrecsListHeader* header,
            int minCapacity
        )
        {
            var size = GrowBlockSize(header->Capacity, minCapacity);
            var grown = (TrecsListHeader*)
                heap.Reallocate(handle, size, Alignment, LiveBytes(header));
            grown->Capacity = CapacityOf(size);
            return grown;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static TrecsListHeader* GrowDetached(
            NativeHeapEntry* slot,
            PtrHandle handle,
            NativeHeapDetachLog* log,
            int minCapacity
        )
        {
            var header = (TrecsListHeader*)slot->Address.ToPointer();
            var size = GrowBlockSize(header->Capacity, minCapacity);
            var grown = (TrecsListHeader*)
                DetachedBlock.Reallocate(slot, handle, log, size, Alignment, LiveBytes(header));
            grown->Capacity = CapacityOf(size);
            return grown;
        }
    }
}

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="TrecsList{T}"/>. One heap slot holds the header and
    /// the elements, tagged <c>TypeId&lt;TrecsList&lt;T&gt;&gt;</c>.
    /// </summary>
    public static class TrecsList
    {
        internal static unsafe TrecsList<T> Alloc<T>(
            NativeHeap heap,
            int initialCapacity = 0,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            var size = GetBlockSize<T>(initialCapacity);
            var handle = heap.Alloc(
                size,
                TrecsListLayout<T>.Alignment,
                TypeId<TrecsList<T>>.Value.Value,
                out var address,
                callerFile,
                callerLine
            );
            ((TrecsListHeader*)address.ToPointer())->Capacity = TrecsListLayout<T>.CapacityOf(size);
            return new TrecsList<T>(handle);
        }

        /// <summary>In Burst code that is not in a job, such as an entity callback.</summary>
        public static unsafe TrecsList<T> Alloc<T>(
            in NativeWorldAccessor world,
            int initialCapacity = 0
        )
            where T : unmanaged
        {
            var size = GetBlockSize<T>(initialCapacity);
            var handle = world.ChunkStoreResolver.MutableHeap.Alloc(
                size,
                TrecsListLayout<T>.Alignment,
                TypeId<TrecsList<T>>.Value.Value,
                out var address
            );
            world.ChunkStoreResolver.MutableHeap.RecordSite(handle, world.AccessorId);
            ((TrecsListHeader*)address.ToPointer())->Capacity = TrecsListLayout<T>.CapacityOf(size);
            return new TrecsList<T>(handle);
        }

        public static TrecsList<T> Alloc<T>(
            SystemWorld world,
            int initialCapacity = 0,
            [CallerFilePath] string callerFile = null,
            [CallerLineNumber] int callerLine = 0
        )
            where T : unmanaged
        {
            var list = Alloc<T>(world.ToNative(), initialCapacity);
            NativeHeap.RecordCallerInCSharp(world, list.Handle, callerFile, callerLine);
            return list;
        }

        static int GetBlockSize<T>(int capacity)
            where T : unmanaged
        {
            CollectionChecks.CheckCapacity(capacity);
            CollectionChecks.CheckAlignment(
                TrecsListLayout<T>.Alignment,
                DetachedBlock.MaxAlignment
            );
            return TrecsListLayout<T>.BlockSizeFor(capacity);
        }
    }

    /// <summary>
    /// A growable list of unmanaged values on the world's <see cref="NativeHeap"/>, held by
    /// a 4-byte handle that never changes, so a component can carry it.
    ///
    /// <para>Views: <see cref="TrecsListRead{T}"/> and <see cref="TrecsListWrite{T}"/>, on
    /// every thread. A write view grows, in a job too: it grows into a detached block that the
    /// heap moves back into its pages at the next phase boundary. <c>AddNoResize</c> skips the
    /// capacity branch.</para>
    ///
    /// <para><b>Write discipline.</b> <c>Write</c> and <c>EnsureCapacity</c> take
    /// <c>this ref TrecsList&lt;T&gt;</c>, so writing through an <c>in</c> parameter or an
    /// <c>IRead&lt;...&gt;</c> aspect field is a compile error.</para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public readonly struct TrecsList<T> : IEquatable<TrecsList<T>>
        where T : unmanaged
    {
        public readonly PtrHandle Handle;

        // Internal so external code can't fabricate a TrecsList<T> from an arbitrary uint.
        internal TrecsList(PtrHandle handle)
        {
            Handle = handle;
        }

        public readonly bool IsNull => Handle.IsNull;

        // Readonly so an OnRemoved observer, which gets the component as `in`, can dispose.
        internal readonly unsafe void Dispose(NativeHeap heap)
        {
            ResolveSlot(in heap.Resolver, out _);
            heap.Free(Handle);
        }

        /// <summary>In Burst code that is not in a job, such as an entity callback.</summary>
        public readonly unsafe void Dispose(in NativeWorldAccessor world)
        {
            var resolver = world.ChunkStoreResolver;
            ResolveSlot(in resolver, out _);
            resolver.MutableHeap.Free(Handle);
        }

        public readonly void Dispose(SystemWorld world) => Dispose(world.ToNative());

        internal readonly unsafe void EnsureCapacity(NativeHeap heap, int minCapacity)
        {
            CollectionChecks.CheckCapacity(minCapacity);
            var header = (TrecsListHeader*)ResolveSlot(in heap.Resolver, out _).Address.ToPointer();
            if (minCapacity > header->Capacity)
            {
                TrecsListLayout<T>.Grow(heap, Handle, header, minCapacity);
            }
        }

        public readonly TrecsListRead<T> Read(in NativeWorldAccessor nativeWorld) =>
            Read(nativeWorld.ChunkStoreResolver);

        /// <summary>Opens a read view for Burst code on the main thread.</summary>
        public readonly TrecsListRead<T> Read(SystemWorld world) => Read(world.ToNative());

        internal readonly TrecsListWrite<T> Write(in NativeWorldAccessor nativeWorld)
        {
            nativeWorld.AssertCanMutateHeap();
            return Write(nativeWorld.ChunkStoreResolver);
        }

        /// <summary>
        /// Burst-compatible read view. Pass a resolver from
        /// <see cref="WorldAccessor.NativeHeapResolver"/> or
        /// <see cref="NativeWorldAccessor.ChunkStoreResolver"/>. Throws if the handle is
        /// stale or not a <c>TrecsList&lt;T&gt;</c>.
        /// </summary>
        public readonly unsafe TrecsListRead<T> Read(in NativeHeapResolver resolver)
        {
            var entry = ResolveSlot(in resolver, out var slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new TrecsListRead<T>(slot, entry.Safety);
#else
            return new TrecsListRead<T>(slot);
#endif
        }

        // Public access goes through TrecsListExtensions.Write(this ref, ...) so the ref
        // discipline applies. The resolver carries the accessor's role flag.
        internal readonly unsafe TrecsListWrite<T> Write(in NativeHeapResolver resolver)
        {
            resolver.AssertCanMutateHeap();
            var entry = ResolveSlot(in resolver, out var slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new TrecsListWrite<T>(slot, Handle, resolver.DetachLog, entry.Safety);
#else
            return new TrecsListWrite<T>(slot, Handle, resolver.DetachLog);
#endif
        }

        readonly unsafe NativeHeapEntry ResolveSlot(
            in NativeHeapResolver resolver,
            out NativeHeapEntry* slot
        )
        {
            var entry = resolver.ResolveEntryWithSlotPtr(Handle, out slot);
            HeapChecks.CheckTypeHash(
                Handle.Value,
                entry.TypeHash,
                TypeId<TrecsList<T>>.Value.Value
            );
            return entry;
        }

        public readonly bool Equals(TrecsList<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is TrecsList<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(TrecsList<T> left, TrecsList<T> right) => left.Equals(right);

        public static bool operator !=(TrecsList<T> left, TrecsList<T> right) =>
            !left.Equals(right);
    }

    /// <summary>
    /// Mutating operations on <see cref="TrecsList{T}"/>. Each takes
    /// <c>this ref TrecsList&lt;T&gt;</c>, so the caller must hold writable access to the
    /// handle. Same pattern as <see cref="FixedList16Extensions"/>.
    /// </summary>
    public static class TrecsListExtensions
    {
        public static TrecsListWrite<T> Write<T>(
            this ref TrecsList<T> list,
            in NativeWorldAccessor nativeWorld
        )
            where T : unmanaged => list.Write(in nativeWorld);

        public static TrecsListWrite<T> Write<T>(this ref TrecsList<T> list, SystemWorld world)
            where T : unmanaged => list.Write(world.ToNative());

        public static TrecsListWrite<T> Write<T>(
            this ref TrecsList<T> list,
            in NativeHeapResolver resolver
        )
            where T : unmanaged => list.Write(in resolver);

        /// <summary>
        /// Grows the list to hold at least <paramref name="minCapacity"/> elements, doubling
        /// past the current capacity. Main thread; throws if a job still holds a view.
        /// </summary>
        public static void EnsureCapacity<T>(
            this ref TrecsList<T> list,
            SystemWorld world,
            int minCapacity
        )
            where T : unmanaged
        {
            world.Accessor.AssertCanMutateHeap();
            list.EnsureCapacity(world.Accessor.NativeUniqueChunkStore, minCapacity);
        }
    }
}
