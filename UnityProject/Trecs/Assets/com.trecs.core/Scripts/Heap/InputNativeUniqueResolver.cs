using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// Burst-compatible resolver for <see cref="InputNativeUniquePtr{T}"/> reads
    /// inside jobs. Wraps the <see cref="InputNativeUniqueHeap"/>'s allocation
    /// table; copy by value into job structs.
    ///
    /// <para>Resolution is a single hash-table lookup. The backing
    /// <see cref="NativeHashMap{InputPtrHandle,InputAllocation}"/> is
    /// owned by the heap and remains valid for the heap's lifetime — entries
    /// come and go as input frames are allocated and trimmed, but the storage
    /// handle held by this resolver does not need to be refreshed.</para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct InputNativeUniqueResolver
    {
        readonly NativeHashMap<InputPtrHandle, InputAllocation> _allocations;

        internal InputNativeUniqueResolver(
            NativeHashMap<InputPtrHandle, InputAllocation> allocations
        )
        {
            _allocations = allocations;
        }

        /// <summary>
        /// Burst-friendly type-checked resolve. The per-allocation
        /// <see cref="InputAllocation.TypeHash"/> tag is verified against
        /// <see cref="TypeId{T}.Value"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe void* Resolve<T>(InputPtrHandle handle)
            where T : unmanaged
        {
            CheckNotNull(handle);
            var found = _allocations.TryGetValue(handle, out var alloc);
            if (!found)
                ThrowNotFound(handle.Value);
            HeapChecks.CheckTypeHash(handle.Value, alloc.TypeHash.Value, TypeId<T>.Value.Value);
            return (void*)alloc.Ptr;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckNotNull(InputPtrHandle handle)
        {
            if (handle.IsNull)
                throw new InvalidOperationException("Cannot resolve a null InputPtrHandle");
        }

        /// <summary>
        /// Type-checked resolve of an <see cref="InputNativeArrayPtr{T}"/>. Null gives an empty span.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe ReadOnlySpan<T> ResolveArray<T>(InputPtrHandle handle)
            where T : unmanaged
        {
            if (handle.IsNull)
            {
                return default;
            }

            var found = _allocations.TryGetValue(handle, out var alloc);
            if (!found)
                ThrowNotFound(handle.Value);
            HeapChecks.CheckTypeHash(handle.Value, alloc.TypeHash.Value, ArrayTag<T>().Value);
            return new ReadOnlySpan<T>((void*)alloc.Ptr, alloc.Size / UnsafeUtility.SizeOf<T>());
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowNotFound(long handle) =>
            throw new InvalidOperationException(
                $"InputNativeUniqueResolver: handle {handle} not found (already-trimmed frame, stale handle, or wrong heap?)"
            );

        // An array allocation's type tag: the element's TypeId, changed so that a single value of the element type
        // never matches it. Derived, not a TypeId of its own, so explicit type ids need no extra entry.
        internal static TypeId ArrayTag<T>()
            where T : unmanaged => new(TypeId<T>.Value.Value ^ unchecked((int)0x9E3779B9));
    }

    /// <summary>
    /// Per-allocation record stored in <see cref="InputNativeUniqueHeap"/>'s
    /// allocation table. <see cref="Ptr"/> is owned by the heap and freed when
    /// the allocating frame is trimmed; <see cref="Size"/> is the byte length
    /// of the allocation, used by the Serialize path; <see cref="TypeHash"/>
    /// is the <see cref="TypeId"/> the allocation was created with, used by
    /// <see cref="InputNativeUniqueResolver.Resolve{T}"/> and the main-thread
    /// <c>InputNativeUniqueHeap.ResolveUnsafePtr&lt;T&gt;</c> to catch wrong-T
    /// reads structurally (the tag round-trips through Serialize/Deserialize).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal readonly struct InputAllocation
    {
        public readonly IntPtr Ptr;
        public readonly int Size;
        public readonly TypeId TypeHash;

        public InputAllocation(IntPtr ptr, int size, TypeId typeHash)
        {
            Ptr = ptr;
            Size = size;
            TypeHash = typeHash;
        }
    }
}
