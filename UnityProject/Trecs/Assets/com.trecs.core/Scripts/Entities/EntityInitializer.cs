using System.ComponentModel;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    /// <summary>
    /// Provides a fluent interface for setting initial component values on a newly created entity before submission.
    /// </summary>
    public readonly ref struct EntityInitializer
    {
        readonly GroupIndex _group;
        readonly IterableDictionary<TypeId, IComponentArray> _groupDictionary;
        readonly int _indexInTransientBuffer;
#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
        readonly EntityInitializationTracker _tracker;
        readonly int _trackingId;
#endif

        /// <summary>
        /// The <see cref="EntityHandle"/> identifying the entity being initialized.
        /// </summary>
        public readonly EntityHandle Handle;

        /// <summary>
        /// Creates a new initializer targeting a specific entity in a transient component buffer.
        /// </summary>
        public EntityInitializer(
            GroupIndex group,
            IterableDictionary<TypeId, IComponentArray> groupDictionary,
            in EntityHandle id,
            int indexInTransientBuffer
#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            ,
            EntityInitializationTracker tracker,
            int trackingId
#endif
        )
        {
            _groupDictionary = groupDictionary;
            _group = group;
            _indexInTransientBuffer = indexInTransientBuffer;
            this.Handle = id;

#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            _tracker = tracker;
            _trackingId = trackingId;
#endif
        }

        /// <summary>
        /// Validates that all required components have been set on this entity (debug builds only).
        /// </summary>
        public EntityInitializer AssertComplete()
        {
#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            _tracker?.ValidateEntry(_trackingId);
#endif

            return this;
        }

        /// <summary>
        /// Sets the initial value of component <typeparamref name="T"/> on this entity.
        /// </summary>
        /// <param name="component">The component value to assign.</param>
        public EntityInitializer Set<T>(in T component)
            where T : unmanaged, IEntityComponent
        {
            bool found = _groupDictionary.TryGetValue(TypeId<T>.Value, out var typeSafeDictionary);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (!found)
            {
                throw new TrecsException(
                    $"Expected to find component type '{typeof(T).GetPrettyName()}' associated with entity initializer but none was found, while adding to group {_group}"
                );
            }
#endif

#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            _tracker?.MarkComponentSet(_trackingId, TypeId<T>.Value, _group);
#endif

            var dictionary = (IComponentArray<T>)typeSafeDictionary;
            dictionary.GetValueAtIndexByRef(_indexInTransientBuffer) = component;

            return this;
        }

        /// <summary>
        /// Type-erased version of Set for runtime-determined component types.
        /// Copies raw bytes from <paramref name="valuePtr"/> into the component buffer.
        /// </summary>
        internal unsafe EntityInitializer SetRawImpl(TypeId componentId, void* valuePtr)
        {
            bool found = _groupDictionary.TryGetValue(componentId, out var componentArray);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (!found)
            {
                throw new TrecsException(
                    $"Expected to find component with ID '{componentId.Value}' associated with entity initializer but none was found, while adding to group {_group}"
                );
            }
#endif

#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            _tracker?.MarkComponentSet(_trackingId, componentId, _group);
#endif

            int elementSize = componentArray.ElementSize;
            byte* destPtr =
                (byte*)componentArray.GetUnsafePtr() + _indexInTransientBuffer * elementSize;
            UnsafeUtility.MemCpy(destPtr, valuePtr, elementSize);

            return this;
        }
    }
}

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class EntityInitializerExtensions
    {
        public static unsafe EntityInitializer SetRaw(
            this EntityInitializer initializer,
            TypeId componentId,
            void* valuePtr
        )
        {
            return initializer.SetRawImpl(componentId, valuePtr);
        }
    }
}
