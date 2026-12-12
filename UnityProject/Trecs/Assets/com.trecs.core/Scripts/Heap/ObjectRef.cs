using System;
using System.Runtime.CompilerServices;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="ObjectRef{T}"/>.
    /// <see cref="Alloc{T}(WorldAccessor)"/> allocates persistent snapshotted state;
    /// <see cref="AllocInput{T}(WorldAccessor)"/> allocates input-frame state freed automatically
    /// when the input frame is trimmed.
    /// </summary>
    public static class ObjectRef
    {
        public static ObjectRef<T> Alloc<T>(WorldAccessor world)
            where T : class
        {
            world.AssertCanMutateHeap();
            return world.UniqueHeap.AllocUnique<T>();
        }

        public static ObjectRef<T> Alloc<T>(WorldAccessor world, T value)
            where T : class
        {
            world.AssertCanMutateHeap();
            return world.UniqueHeap.AllocUnique<T>(value);
        }

        public static ObjectRef<T> AllocInput<T>(WorldAccessor world)
            where T : class
        {
            world.AssertCanAddInputsHeap();
            return world.InputUniqueHeap.Alloc<T>(world.FixedFrame);
        }

        public static ObjectRef<T> AllocInput<T>(WorldAccessor world, T value)
            where T : class
        {
            world.AssertCanAddInputsHeap();
            return world.InputUniqueHeap.Alloc<T>(world.FixedFrame, value);
        }
    }

    /// <summary>
    /// Exclusive-ownership handle to a managed (class) object on the heap.
    /// Blittable so it can live in Burst components; allocated, resolved, and freed from C# on
    /// the main thread. Persistent handles must be disposed explicitly; input-allocated handles
    /// are read-only and freed automatically when the input frame is trimmed.
    /// </summary>
    public readonly struct ObjectRef<T> : IEquatable<ObjectRef<T>>
        where T : class
    {
        public readonly PtrHandle Handle;

        internal ObjectRef(PtrHandle handle)
        {
            Handle = handle;
        }

        public readonly bool IsNull
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Handle.IsNull;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly T Get(UniqueHeap heap) => heap.GetEntry<T>(Handle.Value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly T Get(World world) =>
            Handle.IsInput ? world.InputUniqueHeap.ResolveValue<T>(Handle) : Get(world.UniqueHeap);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly T Get(WorldAccessor world) =>
            Handle.IsInput ? world.InputUniqueHeap.ResolveValue<T>(Handle) : Get(world.UniqueHeap);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool TryGet(UniqueHeap heap, out T value)
        {
            if (IsNull)
            {
                value = null;
                return false;
            }
            value = heap.GetEntry<T>(Handle.Value);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool TryGet(World world, out T value) =>
            Handle.IsInput
                ? world.InputUniqueHeap.TryResolveValue<T>(Handle, out value)
                : TryGet(world.UniqueHeap, out value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool TryGet(WorldAccessor world, out T value)
        {
            if (IsNull)
            {
                value = null;
                return false;
            }

            if (Handle.IsInput)
            {
                return world.InputUniqueHeap.TryResolveValue<T>(Handle, out value);
            }

            if (world.UniqueHeap.TryGetEntry(Handle.Value, out var entry))
            {
                TrecsAssert.That(
                    entry.Type == typeof(T),
                    "Expected heap memory address ({0}) to be of type {1}, but found type {2}",
                    Handle.Value,
                    typeof(T),
                    entry.Type
                );
                value = (T)entry.Value;
                return true;
            }

            value = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool CanGet(World world)
        {
            if (IsNull)
                return false;
            return Handle.IsInput
                ? world.InputUniqueHeap.ContainsEntry(Handle)
                : world.UniqueHeap.TryGetEntry(Handle.Value, out _);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool CanGet(WorldAccessor world)
        {
            if (IsNull)
                return false;
            return Handle.IsInput
                ? world.InputUniqueHeap.ContainsEntry(Handle)
                : world.UniqueHeap.TryGetEntry(Handle.Value, out _);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void Set(UniqueHeap heap, T value)
        {
            TrecsAssert.That(
                !Handle.IsInput,
                "Cannot Set an input-allocated ObjectRef; input allocations are read-only"
            );
            heap.SetEntry(Handle.Value, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void Set(WorldAccessor world, T value)
        {
            world.AssertCanMutateHeap();
            Set(world.UniqueHeap, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void Set(World world, T value) => Set(world.UniqueHeap, value);

        internal readonly void Dispose(UniqueHeap heap)
        {
            TrecsAssert.That(!IsNull);
            TrecsAssert.That(
                !Handle.IsInput,
                "Cannot Dispose an input-allocated ObjectRef; input allocations are freed on frame trim"
            );
            heap.DisposeEntry<T>(Handle.Value);
        }

        internal readonly void Dispose(World world) => Dispose(world.UniqueHeap);

        public readonly void Dispose(WorldAccessor world)
        {
            world.AssertCanMutateHeap();
            Dispose(world.UniqueHeap);
        }

        public readonly bool Equals(ObjectRef<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is ObjectRef<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(ObjectRef<T> left, ObjectRef<T> right) => left.Equals(right);

        public static bool operator !=(ObjectRef<T> left, ObjectRef<T> right) =>
            !left.Equals(right);
    }

    public static class ObjectRefExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Set<T>(this ref ObjectRef<T> ptr, WorldAccessor world, T value)
            where T : class => ptr.Set(world, value);
    }
}
