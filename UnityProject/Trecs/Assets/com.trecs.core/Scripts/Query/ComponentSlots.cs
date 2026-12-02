using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trecs.Collections;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    /// <summary>
    /// Per world: one <see cref="ComponentSlot"/> for each component type in each group, and the
    /// lookup entries of scheduled jobs. A schedule then resolves an array, its safety handle and
    /// its template facts with two array reads instead of a dictionary lookup each. A snapshot
    /// reads the same slots by group.
    /// </summary>
    internal sealed unsafe class ComponentSlots : IDisposable
    {
        readonly ComponentStore _componentStore;
        readonly WorldInfo _worldInfo;
        readonly ComponentArraySerializerRegistry _serializers;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        readonly WorldSafetyManager _safetyManager;
#endif

        // By ComponentTypeIndex, then group index; filled on first use.
        ComponentSlot[][] _slotsByType = new ComponentSlot[64][];

        // By group index: the slots of a group in the order of its component arrays. Arrays only
        // get added to a group, so an entry is rebuilt only when its group has more arrays.
        readonly ComponentSlot[][] _slotsByGroup;

        // By ComponentTypeIndex: the entries for each candidate group list; most types have one or two.
        List<LookupEntries>[] _lookupsByType = new List<LookupEntries>[64];

        public ComponentSlots(
            ComponentStore componentStore,
            WorldInfo worldInfo,
            ComponentArraySerializerRegistry serializers,
            WorldSafetyManager safetyManager
        )
        {
            _componentStore = componentStore;
            _worldInfo = worldInfo;
            _serializers = serializers;
            _slotsByGroup = new ComponentSlot[componentStore.GroupEntityComponentsDB.Length][];
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _safetyManager = safetyManager;
#endif
        }

        public ComponentSlot Get<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            return Get(ComponentTypeIndex<T>.Value, TypeId<T>.Value, group);
        }

        /// <summary>The slots of a group, in the order of its component arrays.</summary>
        public ComponentSlot[] GetGroupSlots(GroupIndex group)
        {
            var arrays = _componentStore.GetDBGroup(group);
            var slots = _slotsByGroup[group.Index];
            if (slots != null && slots.Length == arrays.Count)
            {
                return slots;
            }

            slots = new ComponentSlot[arrays.Count];
            for (int k = 0; k < slots.Length; k++)
            {
                var id = arrays.UnsafeKeys[k].Key;
                slots[k] = Get(ComponentTypeIndex.Of(id), id, group);
            }

            _slotsByGroup[group.Index] = slots;
            return slots;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ComponentSlot Get(int typeIndex, TypeId id, GroupIndex group)
        {
            if (typeIndex >= _slotsByType.Length)
            {
                Array.Resize(ref _slotsByType, Math.Max(typeIndex + 1, _slotsByType.Length * 2));
            }

            var byGroup = _slotsByType[typeIndex] ??= new ComponentSlot[
                _componentStore.GroupEntityComponentsDB.Length
            ];
            return byGroup[group.Index] ??= CreateSlot(id, group);
        }

        ComponentSlot CreateSlot(TypeId id, GroupIndex group)
        {
            var template = _worldInfo.GetResolvedTemplateForGroup(group);
            var declaration = template.TryGetComponentDeclaration(TypeId.ToType(id));
            return new ComponentSlot(
                _componentStore.GetDBGroup(group),
                id,
                template,
                declaration,
                declaration != null && template.IsVariableUpdateOnly(declaration),
                _serializers
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                ,
                _safetyManager.GetReadHandle(ResourceId.Component(id), group)
#endif
            );
        }

        /// <summary>
        /// Entries for a lookup over these groups, shared by every lookup over them. Held across one
        /// schedule only: entries refill in place once an array they point into changed, which happens
        /// only while no job runs.
        /// </summary>
        public LookupEntries GetLookupEntries<T>(ReadOnlyList<GroupIndex> groups)
            where T : unmanaged, IEntityComponent
        {
            int typeIndex = ComponentTypeIndex<T>.Value;
            if (typeIndex >= _lookupsByType.Length)
            {
                Array.Resize(
                    ref _lookupsByType,
                    Math.Max(typeIndex + 1, _lookupsByType.Length * 2)
                );
            }

            var lookups = _lookupsByType[typeIndex] ??= new List<LookupEntries>(1);
            for (int i = 0; i < lookups.Count; i++)
            {
                var cached = lookups[i];
                if (cached.GroupsIdentity != groups.Identity)
                {
                    continue;
                }

                TrecsDebugAssert.That(
                    cached.Candidates.Length == groups.Count,
                    "A group list changed after a lookup first used it: the entries keep the groups they first saw"
                );

                if (cached.CheckedChangeCount != ComponentArrayChanges.Count)
                {
                    if (HasLookupEntriesChanged(cached))
                    {
                        FillLookupEntries<T>(cached);
                    }

                    cached.CheckedChangeCount = ComponentArrayChanges.Count;
                }

                return cached;
            }

            var created = CreateLookupEntries<T>(groups);
            lookups.Add(created);
            FillLookupEntries<T>(created);
            created.CheckedChangeCount = ComponentArrayChanges.Count;
            return created;
        }

        LookupEntries CreateLookupEntries<T>(ReadOnlyList<GroupIndex> groups)
            where T : unmanaged, IEntityComponent
        {
            int count = groups.Count;
            var cached = new LookupEntries
            {
                GroupsIdentity = groups.Identity,
                Candidates = new GroupIndex[count],
                CandidateSlots = new ComponentSlot[count],
                SeenArrays = new IComponentArray[count],
                SeenVersions = new int[count],
            };
            for (int i = 0; i < count; i++)
            {
                cached.Candidates[i] = groups[i];
                cached.CandidateSlots[i] = Get<T>(groups[i]);
            }

            if (count > 0)
            {
                cached.Entries = (NativeComponentLookupEntry*)
                    UnsafeUtility.MallocTracked(
                        (long)count * UnsafeUtility.SizeOf<NativeComponentLookupEntry>(),
                        UnsafeUtility.AlignOf<NativeComponentLookupEntry>(),
                        Allocator.Persistent,
                        callstacksToSkip: 1
                    );
            }

            return cached;
        }

        static bool HasLookupEntriesChanged(LookupEntries cached)
        {
            for (int i = 0; i < cached.CandidateSlots.Length; i++)
            {
                var array = cached.CandidateSlots[i].Array;
                if (
                    array != cached.SeenArrays[i]
                    || (array != null && array.Version != cached.SeenVersions[i])
                )
                {
                    return true;
                }
            }

            return false;
        }

        // An entry for each candidate that holds entities: an empty group has nothing to reach.
        static void FillLookupEntries<T>(LookupEntries cached)
            where T : unmanaged, IEntityComponent
        {
            cached.Count = 0;
            cached.GroupList.Clear();
            for (int i = 0; i < cached.CandidateSlots.Length; i++)
            {
                var array = cached.CandidateSlots[i].Array;
                cached.SeenArrays[i] = array;
                cached.SeenVersions[i] = array?.Version ?? 0;
                if (array == null || array.Count == 0)
                {
                    continue;
                }

                // The raw pointer, past the NativeList's own safety handle: the lookup's handle and
                // the scheduler guard the data.
                var buffer = ((IComponentArray<T>)array).GetValues(out var count);
                cached.Entries[cached.Count++] = new NativeComponentLookupEntry
                {
                    GroupIndex = cached.Candidates[i],
                    DataPtr = buffer.GetRawPointer(out _),
                    Count = count,
                };
                cached.GroupList.Add(cached.Candidates[i]);
            }
        }

        public void Dispose()
        {
            foreach (var lookups in _lookupsByType)
            {
                if (lookups == null)
                {
                    continue;
                }

                foreach (var cached in lookups)
                {
                    if (cached.Entries != null)
                    {
                        UnsafeUtility.FreeTracked(cached.Entries, Allocator.Persistent);
                        cached.Entries = null;
                    }
                }
            }

            _lookupsByType = new List<LookupEntries>[0];
        }
    }

    /// <summary>
    /// One component type in one group. Groups and templates are fixed after world build, and a
    /// group's component array, once it exists, is never replaced, so everything here resolves once.
    /// </summary>
    internal sealed class ComponentSlot
    {
        readonly IterableDictionary<TypeId, IComponentArray> _groupArrays;
        readonly ComponentArraySerializerRegistry _serializers;
        IComponentArray _array;
        IComponentArraySerializerDispatcher _dispatcher;
        bool _isDispatcherResolved;

        // Arrays only get added to a group, so the dictionary is searched again only when it grew.
        int _searchedArrayCount = -1;

        public readonly TypeId Id;

        public readonly ResolvedTemplate Template;

        // Null: the group's template lacks the component.
        public readonly IResolvedComponentDeclaration Declaration;

        public readonly bool IsVariableUpdateOnly;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        // The pooled handle of this (component, group), for reads and writes alike.
        public readonly AtomicSafetyHandle Safety;
#endif

        public ComponentSlot(
            IterableDictionary<TypeId, IComponentArray> groupArrays,
            TypeId id,
            ResolvedTemplate template,
            IResolvedComponentDeclaration declaration,
            bool isVariableUpdateOnly,
            ComponentArraySerializerRegistry serializers
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            ,
            AtomicSafetyHandle safety
#endif
        )
        {
            _groupArrays = groupArrays;
            _serializers = serializers;
            Id = id;
            Template = template;
            Declaration = declaration;
            IsVariableUpdateOnly = isVariableUpdateOnly;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            Safety = safety;
#endif
        }

        /// <summary>Null until the group materializes its arrays.</summary>
        public IComponentArray Array
        {
            get
            {
                if (_array == null && _groupArrays.Count != _searchedArrayCount)
                {
                    _searchedArrayCount = _groupArrays.Count;
                    _groupArrays.TryGetValue(Id, out _array);
                }

                return _array;
            }
        }

        /// <summary>
        /// How a snapshot writes the array. Null: it blits the values. Resolved on first use:
        /// serializers register before the first snapshot.
        /// </summary>
        public IComponentArraySerializerDispatcher Dispatcher
        {
            get
            {
                if (!_isDispatcherResolved)
                {
                    _serializers.TryGetDispatcher(TypeId.ToType(Id), out _dispatcher);
                    _isDispatcherResolved = true;
                }

                return _dispatcher;
            }
        }
    }

    /// <summary>
    /// A dense index per component type, the same in every world, for tables indexed by type.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class ComponentTypeIndex
    {
        static readonly Dictionary<TypeId, int> _indices = new();

        internal static int Of(TypeId id)
        {
            lock (_indices)
            {
                if (!_indices.TryGetValue(id, out var index))
                {
                    index = _indices.Count;
                    _indices.Add(id, index);
                }

                return index;
            }
        }
    }

    internal static class ComponentTypeIndex<T>
        where T : unmanaged, IEntityComponent
    {
        internal static readonly int Value = ComponentTypeIndex.Of(TypeId<T>.Value);
    }
}
