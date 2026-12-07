using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Static factories for <see cref="InputNativeArrayPtr{T}"/>. Allocation is gated to
    /// input-role accessors, as for <see cref="InputNativeUniquePtr"/>.
    /// </summary>
    public static class InputNativeArrayPtr
    {
        /// <returns>Null for no items.</returns>
        public static InputNativeArrayPtr<T> Alloc<T>(WorldAccessor world, ReadOnlySpan<T> items)
            where T : unmanaged
        {
            var ptr = Alloc<T>(world, items.Length, out var target);
            items.CopyTo(target);
            return ptr;
        }

        /// <returns>Null for no items.</returns>
        public static InputNativeArrayPtr<T> Alloc<T>(WorldAccessor world, IReadOnlyList<T> items)
            where T : unmanaged
        {
            var ptr = Alloc<T>(world, items.Count, out var target);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = items[i];
            }
            return ptr;
        }

        /// <summary>
        /// Allocates <paramref name="length"/> elements for the caller to fill through
        /// <paramref name="items"/>, before the pointer goes into an input. Contents start undefined.
        /// </summary>
        /// <returns>Null when length is 0.</returns>
        public static InputNativeArrayPtr<T> Alloc<T>(
            WorldAccessor world,
            int length,
            out Span<T> items
        )
            where T : unmanaged
        {
            world.AssertCanAddInputsHeap();
            return world.InputNativeUniqueHeap.AllocArray<T>(world.FixedFrame, length, out items);
        }
    }

    /// <summary>
    /// Pointer to an array of any length, allocated through the input pipeline: the
    /// variable-size form of <see cref="InputNativeUniquePtr{T}"/>, with the same lifetime and
    /// rules. The input heap saves only the elements, so a recording holds no unused capacity.
    /// Null for no elements, and reads as an empty span then. Burst-compatible.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public readonly struct InputNativeArrayPtr<T> : IEquatable<InputNativeArrayPtr<T>>
        where T : unmanaged
    {
        public readonly InputPtrHandle Handle;

        internal InputNativeArrayPtr(InputPtrHandle handle)
        {
            Handle = handle;
        }

        public readonly bool IsNull
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get { return Handle.IsNull; }
        }

        /// <summary>Main-thread read, in C#.</summary>
        public readonly ReadOnlySpan<T> Read(WorldAccessor world) =>
            world.InputNativeUniqueHeap.ResolveArray<T>(Handle);

        /// <summary>Main-thread read, in Burst or C#.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ReadOnlySpan<T> Read(SystemWorld world) =>
            world.Data.InputResolver.ResolveArray<T>(Handle);

        /// <summary>Read in a job. Pass a resolver obtained via <see cref="InputNativeUniqueHeap.Resolver"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ReadOnlySpan<T> Read(in InputNativeUniqueResolver resolver) =>
            resolver.ResolveArray<T>(Handle);

        public readonly bool Equals(InputNativeArrayPtr<T> other) => Handle.Equals(other.Handle);

        public override readonly bool Equals(object obj) =>
            obj is InputNativeArrayPtr<T> other && Equals(other);

        public override readonly int GetHashCode() => Handle.GetHashCode();

        public static bool operator ==(InputNativeArrayPtr<T> l, InputNativeArrayPtr<T> r) =>
            l.Equals(r);

        public static bool operator !=(InputNativeArrayPtr<T> l, InputNativeArrayPtr<T> r) =>
            !l.Equals(r);
    }
}
