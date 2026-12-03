using System;
using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// A component across the groups of a lookup. Reads what the world holds now, so it also sees
    /// entities that came after it was made.
    /// </summary>
    internal readonly struct ComponentLookup
    {
        readonly UnsafeList<ComponentColumn> _columns;
        readonly UnsafeList<int> _columnByGroup;

        public ComponentLookup(UnsafeList<ComponentColumn> columns, UnsafeList<int> columnByGroup)
        {
            _columns = columns;
            _columnByGroup = columnByGroup;
        }

        public bool IsCreated
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _columnByGroup.IsCreated;
        }

        /// <summary>Throws if the group is not in the lookup, or never had entities.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NativeBuffer<T> GetValues<T>(GroupIndex group)
            where T : unmanaged
        {
            var values = FindValues<T>(group);
            if (!values.IsCreated)
            {
                ThrowGroupNotInLookup<T>(group);
            }

            return values;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet<T>(EntityIndex entity, out T value)
            where T : unmanaged
        {
            var values = FindValues<T>(entity.GroupIndex);
            bool exists = entity.Index < values.Length;
            value = exists ? values[entity.Index] : default;
            return exists;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Exists<T>(EntityIndex entity)
            where T : unmanaged => entity.Index < FindValues<T>(entity.GroupIndex).Length;

        /// <returns>Default: the group is not in the lookup, or never had entities.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe NativeBuffer<T> FindValues<T>(GroupIndex group)
            where T : unmanaged
        {
            int index = group.IsNull ? ComponentTable.NoColumn : _columnByGroup[group.Index];
            if (index == ComponentTable.NoColumn)
            {
                return default;
            }

            ref var column = ref _columns.ElementAt(index);
            return new NativeBuffer<T>(
                (T*)column.Values.GetRawPointer(out _),
                column.ReadableCount
            );
        }

        // Not inlined: the string formatting would grow every call site.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowGroupNotInLookup<T>(GroupIndex group)
        {
            ThrowGroupNotInLookupManaged<T>(group);
            throw new InvalidOperationException(
                "NativeComponentLookup: the entity's group is not in this lookup's permitted group set. Add the group to the lookup's [FromWorld] or schedule-time TagSet."
            );
        }

        // Burst cannot compile the type name, so there the message above has to do.
        [BurstDiscard]
        static void ThrowGroupNotInLookupManaged<T>(GroupIndex group)
        {
            var containerName = $"NativeComponentLookup<{typeof(T).Name}>";
            throw new GroupNotInContainerException(
                containerName,
                group.GetHashCode(),
                $"{containerName}: entity belongs to {group}, which is not in this lookup's permitted group set. Add the group to the lookup's [FromWorld] or schedule-time TagSet."
            );
        }
    }
}

namespace Trecs
{
    /// <summary>
    /// Reads a component of any entity of a set of groups, by <see cref="EntityIndex"/>, in a job:
    /// a <c>[FromWorld]</c> field. Trecs orders the job against other jobs that use the component
    /// in these groups. The safety handle is of this lookup alone, so that two lookups of one
    /// component type do not count as a conflict.
    /// </summary>
    [NativeContainer]
    [NativeContainerIsReadOnly]
    public readonly struct NativeComponentLookupRead<T>
        where T : unmanaged, IEntityComponent
    {
        readonly ComponentLookup _lookup;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        readonly AtomicSafetyHandle m_Safety;

        // Names the container in the messages of the safety system.
        static readonly SharedStatic<int> s_staticSafetyId = SharedStatic<int>.GetOrCreate<
            NativeComponentLookupRead<T>
        >();

        internal static int StaticSafetyId
        {
            get
            {
                if (s_staticSafetyId.Data == 0)
                {
                    s_staticSafetyId.Data = AtomicSafetyHandle.NewStaticSafetyId<
                        NativeComponentLookupRead<T>
                    >();
                }

                return s_staticSafetyId.Data;
            }
        }
#endif

        internal NativeComponentLookupRead(
            in ComponentLookup lookup
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            ,
            AtomicSafetyHandle safety,
            int staticSafetyId
#endif
        )
        {
            _lookup = lookup;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            m_Safety = safety;
            AtomicSafetyHandle.SetStaticSafetyId(ref m_Safety, staticSafetyId);
#endif
        }

        public bool IsCreated
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _lookup.IsCreated;
        }

        public ref readonly T this[EntityIndex entityIndex]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                CheckAccess();
                return ref _lookup.GetValues<T>(entityIndex.GroupIndex)[entityIndex.Index];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(EntityIndex entityIndex, out T value)
        {
            CheckAccess();
            return _lookup.TryGet(entityIndex, out value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Exists(EntityIndex entityIndex)
        {
            CheckAccess();
            return _lookup.Exists<T>(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal NativeComponentBufferRead<T> GetBufferForGroupInternal(GroupIndex group)
        {
            CheckAccess();
            return new(_lookup.GetValues<T>(group)
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                , m_Safety
#endif
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void CheckAccess()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            AtomicSafetyHandle.CheckReadAndThrow(m_Safety);
#endif
        }
    }

    /// <summary>
    /// As <see cref="NativeComponentLookupRead{T}"/>, and also writes.
    /// </summary>
    [NativeContainer]
    public readonly struct NativeComponentLookupWrite<T>
        where T : unmanaged, IEntityComponent
    {
        readonly ComponentLookup _lookup;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        readonly AtomicSafetyHandle m_Safety;

        // Names the container in the messages of the safety system.
        static readonly SharedStatic<int> s_staticSafetyId = SharedStatic<int>.GetOrCreate<
            NativeComponentLookupWrite<T>
        >();

        internal static int StaticSafetyId
        {
            get
            {
                if (s_staticSafetyId.Data == 0)
                {
                    s_staticSafetyId.Data = AtomicSafetyHandle.NewStaticSafetyId<
                        NativeComponentLookupWrite<T>
                    >();
                }

                return s_staticSafetyId.Data;
            }
        }
#endif

        internal NativeComponentLookupWrite(
            in ComponentLookup lookup
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            ,
            AtomicSafetyHandle safety,
            int staticSafetyId
#endif
        )
        {
            _lookup = lookup;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            m_Safety = safety;
            AtomicSafetyHandle.SetStaticSafetyId(ref m_Safety, staticSafetyId);
#endif
        }

        public bool IsCreated
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _lookup.IsCreated;
        }

        public ref T this[EntityIndex entityIndex]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                CheckAccess();
                return ref _lookup.GetValues<T>(entityIndex.GroupIndex)[entityIndex.Index];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(EntityIndex entityIndex, out T value)
        {
            CheckAccess();
            return _lookup.TryGet(entityIndex, out value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Exists(EntityIndex entityIndex)
        {
            CheckAccess();
            return _lookup.Exists<T>(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal NativeComponentBufferWrite<T> GetBufferForGroupInternal(GroupIndex group)
        {
            CheckAccess();
            return new(_lookup.GetValues<T>(group)
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                , m_Safety
#endif
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void CheckAccess()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            AtomicSafetyHandle.CheckWriteAndThrow(m_Safety);
#endif
        }
    }
}
