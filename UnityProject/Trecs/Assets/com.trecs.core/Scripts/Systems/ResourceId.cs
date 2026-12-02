using System;
using System.Runtime.CompilerServices;

namespace Trecs.Internal
{
    /// <summary>
    /// Identifies a trackable resource in the job scheduler — either a component type or a set.
    /// Used as part of a (ResourceId, GroupIndex) composite key for dependency tracking.
    /// </summary>
    public readonly struct ResourceId : IEquatable<ResourceId>
    {
        readonly int _value;

        ResourceId(int value)
        {
            _value = value;
        }

        /// <summary>
        /// Create a ResourceId for a component type. The value is the dense index of the type in
        /// this process, non-negative: the scheduler indexes its state with it. It differs
        /// between runs.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ResourceId Component<T>()
            where T : unmanaged, IEntityComponent => new(ComponentTypeIndex<T>.Value);

        /// <summary>
        /// As <see cref="Component{T}"/>, for a type known only at runtime. Takes a lock and a
        /// dictionary lookup.
        /// </summary>
        public static ResourceId Component(TypeId id) => new(ComponentTypeIndex.Of(id));

        /// <summary>
        /// Create a ResourceId for a set.
        /// Bit 31 is forced on to ensure sets occupy the negative half of the key space,
        /// guaranteeing no collision with component ResourceIds.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ResourceId Set(SetId id) => new(id.Value | unchecked((int)0x80000000));

        public int Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ResourceId other) => _value == other._value;

        public override bool Equals(object obj) => obj is ResourceId other && Equals(other);

        public override int GetHashCode() => _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(ResourceId a, ResourceId b) => a._value == b._value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(ResourceId a, ResourceId b) => a._value != b._value;
    }
}
