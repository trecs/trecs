using System;
using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Mathematics;

namespace Trecs
{
    /// <summary>
    /// A transient entity identifier composed of a buffer index within a specific group.
    /// Secondary to <see cref="EntityHandle"/>: prefer handles in user code, since they
    /// remain stable across structural changes. An <see cref="EntityIndex"/> is only
    /// guaranteed valid until the next entity submission — any add, remove, or tag-change
    /// that touches the entity's group may shift buffer positions, and switching the
    /// entity's partition moves it to a different group entirely.
    /// <para>
    /// Use this overload set in hot loops where a handle has already been resolved and
    /// you want to perform multiple operations on the same entity without paying the
    /// handle-to-index lookup each time. Round-trip via
    /// <see cref="EntityHandle.ToIndex(WorldAccessor)"/> /
    /// <see cref="ToHandle(WorldAccessor)"/> when you need to cross a submission
    /// boundary.
    /// </para>
    /// </summary>
    public readonly struct EntityIndex
        : IEquatable<EntityIndex>,
            IComparable<EntityIndex>,
            IComparable
    {
        /// <summary>
        /// The index of the entity within its group's component buffers.
        /// </summary>
        public readonly int Index;

        /// <summary>
        /// The group this entity belongs to.
        /// </summary>
        public readonly GroupIndex GroupIndex;

        /// <summary>
        /// A sentinel value representing no entity. Equals <c>default(EntityIndex)</c>
        /// because <c>default(GroupIndex)</c> is <see cref="GroupIndex.Null"/>.
        /// </summary>
        public static EntityIndex Null => default;

        /// <summary>
        /// Returns true if this is the null sentinel value.
        /// </summary>
        public bool IsNull
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get { return GroupIndex.IsNull; }
        }

        /// <inheritdoc/>
        public static bool operator ==(EntityIndex obj1, EntityIndex obj2)
        {
            return obj1.Index == obj2.Index && obj1.GroupIndex == obj2.GroupIndex;
        }

        /// <inheritdoc/>
        public static bool operator !=(EntityIndex obj1, EntityIndex obj2)
        {
            return obj1.Index != obj2.Index || obj1.GroupIndex != obj2.GroupIndex;
        }

        public EntityIndex(int index, GroupIndex groupIndex)
            : this()
        {
            this.Index = index;
            this.GroupIndex = groupIndex;
        }

        /// <inheritdoc/>
        public override bool Equals(object obj)
        {
            return obj is EntityIndex other && Equals(other);
        }

        /// <inheritdoc/>
        public bool Equals(EntityIndex other)
        {
            return other.Index == Index && other.GroupIndex == GroupIndex;
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            // Deterministic across restarts (HashCode.Combine is not).
            // Uses GroupIndex.GetHashCode() (raw value) so null GroupIndex
            // hashes correctly without throwing.
            return unchecked((int)math.hash(new int2(Index, GroupIndex.GetHashCode())));
        }

        /// <inheritdoc/>
        public int CompareTo(EntityIndex other)
        {
            // Compare on raw (1-based) values — null sorts before all real groups.
            return GroupIndex.CompareTo(other.GroupIndex) != 0
                ? GroupIndex.CompareTo(other.GroupIndex)
                : Index.CompareTo(other.Index);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return $"index {Index} group {GroupIndex}";
        }

        /// <summary>
        /// Returns a new EntityIndex in the same group but with a different buffer index.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityIndex WithIndex(int index)
        {
            return new EntityIndex(index, GroupIndex);
        }

        /// <summary>
        /// Resolves this transient index to a stable <see cref="EntityHandle"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal EntityHandle ToHandle(EntityQuerier entitiesQuerier)
        {
            return entitiesQuerier.GetEntityHandle(this);
        }

        /// <summary>
        /// Resolves this transient index to a stable <see cref="EntityHandle"/> using a native accessor.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityHandle ToHandle(ConcurrentWorld accessor)
        {
            return accessor.GetEntityHandle(this);
        }

        /// <inheritdoc/>
        public int CompareTo(object obj)
        {
            if (obj is EntityIndex other)
            {
                return CompareTo(other);
            }

            throw new ArgumentException(
                $"Object must be of type {nameof(EntityIndex)}",
                nameof(obj)
            );
        }

        // ── Entity-targeted operations ──────────────────────────────
        // No handle-to-index lookup cost — call these from hot loops after
        // converting via handle.ToIndex(world) once.

        /// <summary>
        /// Removes the entity at the next submission.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Remove(in ConcurrentWorld world) => world.RemoveEntity(this);

        /// <summary>
        /// Adds tag <typeparamref name="T"/> at the next submission, which moves the entity to the matching group.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetTag<T>(in ConcurrentWorld world)
            where T : struct, ITag => world.SetTag<T>(this);

        /// <summary>
        /// Removes tag <typeparamref name="T"/> at the next submission, which moves the entity to the matching group.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnsetTag<T>(in ConcurrentWorld world)
            where T : struct, ITag => world.UnsetTag<T>(this);

        /// <summary>
        /// Enqueues an input component value for this entity for the next fixed-update frame.
        /// Only callable from <see cref="SystemPhase.Input"/> systems.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddInput<T>(WorldAccessor world, in T value)
            where T : unmanaged, IEntityComponent => world.AddInput(this, value);

        /// <inheritdoc cref="Component{T}(WorldAccessor)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ComponentAccessor<T> Component<T>(WorldAccessor world)
            where T : unmanaged, IEntityComponent => world.Component<T>(this);

        /// <inheritdoc cref="TryComponent{T}(WorldAccessor, out ComponentAccessor{T})"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryComponent<T>(WorldAccessor world, out ComponentAccessor<T> component)
            where T : unmanaged, IEntityComponent => world.TryComponent(this, out component);
    }
}
