using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs
{
    // Members that only C# on the main thread runs: they reach managed state through the scheduler
    // handle, so Burst refuses them at compile time.
    public readonly unsafe partial struct WorldAccessor
    {
        internal RuntimeJobScheduler JobScheduler =>
            (RuntimeJobScheduler)GCHandle.FromIntPtr(_data->Scheduler).Target;

        internal AccessorRecord Record => JobScheduler.GetWorld(Index);

        internal World World => Record.World;

        SystemRunner Runner => World.SystemRunner;

        internal WorldSafetyManager SafetyManager => Runner.SafetyManager;

        /// <summary>
        /// Controls component read/write rules, structural-change rules and heap rules. See
        /// <see cref="AccessorRole"/>.
        /// </summary>
        public AccessorRole Role => Record.Role;

        bool IsFixed => Record.IsFixed;

        bool IsUnrestricted => Record.IsUnrestricted;

        bool IsInput => Record.IsInput;

        bool CanMutateSimulation => Record.CanMutateSimulation;

        /// <summary>True while the world runs the Execute methods of its systems.</summary>
        public bool IsExecutingSystems => Runner.IsExecutingSystems;

        /// <summary>Pauses all phases. Not part of snapshots.</summary>
        public bool IsPaused
        {
            get => Runner.IsPaused;
            set => Runner.IsPaused = value;
        }

        /// <summary>Pauses the fixed phase. Not part of snapshots.</summary>
        public bool FixedIsPaused
        {
            get => Runner.FixedIsPaused;
            set => Runner.FixedIsPaused = value;
        }

        /// <summary>Runs one fixed step at the next tick while <see cref="FixedIsPaused"/>.</summary>
        public void StepFixedFrame() => Runner.StepFixedFrame();

        public string DebugName => Record.DebugName;

        /// <summary>
        /// Source file of the <c>CreateAccessor</c> call that made this accessor, where checks compile
        /// in. Empty elsewhere, and for system accessors, which take their identity from the system type.
        /// </summary>
        public string CreatedAtFile => Record.CreatedAtFile;

        /// <summary>Line of <see cref="CreatedAtFile"/>; 0 where that is empty.</summary>
        public int CreatedAtLine => Record.CreatedAtLine;

        public WorldInfo WorldInfo => World.WorldInfo;

        public bool HasOutstandingJobs => JobScheduler.HasOutstandingJobs;

        /// <summary>The world's shared <see cref="Trecs.BlobCache"/>, for async preload and non-ECS anchoring.</summary>
        public BlobCache BlobCache => World.HeapAllocator.SharedHeap.BlobCache;

        /// <summary>Subscriptions to entity and world events. Not from an Execute method.</summary>
        public EntityEventsBuilder Events
        {
            get
            {
                AssertCanAccessEvents();
                return World.EventsManager.Events(WorldInfo, this, Runner);
            }
        }

        internal IReadOnlyList<int> SortedFixedSystems => Runner.SortedFixedSystems;

        internal IReadOnlyList<int> SortedInputSystems => Runner.SortedInputSystems;

        internal IReadOnlyList<int> SortedEarlyPresentationSystems =>
            Runner.SortedEarlyPresentationSystems;

        internal IReadOnlyList<int> SortedPresentationSystems => Runner.SortedPresentationSystems;

        internal IReadOnlyList<int> SortedLatePresentationSystems =>
            Runner.SortedLatePresentationSystems;

        internal IAccessRecorder AccessRecorder => World.AccessRecorder;

        /// <summary>As <see cref="TrackExternalJob(JobHandle)"/>, with a name for the job debugger and logs.</summary>
        public ExternalJobTracker TrackExternalJob(JobHandle handle, string name)
        {
            var job = new PendingJob { Handle = handle, NameId = JobScheduler.GetNameId(name) };
            _data->Tracker.Track(job);
            return new ExternalJobTracker(this, job);
        }

        public void KickJobs() => Runner.KickJobs();

        public bool SyncMainThread<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent =>
            JobScheduler.SyncMainThread(ResourceId.Component<T>(), group);

        /// <summary>Applies the structural changes queued so far. Not during system execution.</summary>
        public void Submit()
        {
            TrecsAssert.That(
                !Runner.IsExecutingSystems,
                "Accessor {0} cannot submit entities during system execution",
                DebugName
            );
            World.Submit();
        }

        public int CountEntitiesInGroups(ReadOnlyList<GroupIndex> groups)
        {
            int count = 0;
            foreach (var group in groups)
            {
                count += CountEntitiesInGroup(group);
            }

            return count;
        }

        // Per-group component arrays are lazy: the first add into a group allocates them. Warmup
        // allocates them up front.

        public void Warmup(GroupIndex group, int initialCapacity = 1)
        {
            TrecsAssert.That(!group.IsNull, "Cannot warm up null group");
            TrecsAssert.That(initialCapacity >= 0, "initialCapacity must be non-negative");
            var template = WorldInfo.GetResolvedTemplateForGroup(group);
            World.StructuralOps.WarmupGroup(group, initialCapacity, template.ComponentBuilders);
        }

        public void Warmup(TagSet tags, int initialCapacity = 1)
        {
            var groups = WorldInfo.GetGroupsWithTags(tags);
            TrecsAssert.That(groups.Count > 0, "No groups found for tags {0}", tags);
            for (int i = 0; i < groups.Count; i++)
            {
                Warmup(groups[i], initialCapacity);
            }
        }

        public void Warmup<T1>(int initialCapacity = 1)
            where T1 : struct, ITag => Warmup(TagSet<T1>.Value, initialCapacity);

        public void Warmup<T1, T2>(int initialCapacity = 1)
            where T1 : struct, ITag
            where T2 : struct, ITag => Warmup(TagSet<T1, T2>.Value, initialCapacity);

        public void Warmup<T1, T2, T3>(int initialCapacity = 1)
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => Warmup(TagSet<T1, T2, T3>.Value, initialCapacity);

        public void Warmup<T1, T2, T3, T4>(int initialCapacity = 1)
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => Warmup(TagSet<T1, T2, T3, T4>.Value, initialCapacity);

        public void WarmupAllGroups(int initialCapacityPerGroup = 1)
        {
            foreach (var group in WorldInfo.AllGroups)
            {
                Warmup(group, initialCapacityPerGroup);
            }
        }

        public NativeArray<EntityHandle> ReserveEntityHandles(int count, Allocator allocator) =>
            World.StructuralOps.BatchClaimIds(count, allocator);

        /// <summary>
        /// The registry entry of every system, in registration order; indices match
        /// <see cref="SystemEntry.DeclarationIndex"/>.
        /// </summary>
        public IReadOnlyList<SystemEntry> GetSystems() => Runner.Systems;

        /// <summary>For source-generated code: registers an entity callback that runs in C#.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public EntityCallbackSubscription RegisterCallback(
            in QueryBuilder query,
            int priority,
            EntityCallbackEvents events,
            EntitiesAddedObserver observer
        ) =>
            World.EventsManager.AddObserver(
                query.Groups(),
                events,
                priority,
                observer,
                DebugName,
                warnsAtDispose: false
            );

        internal void AddInput<T>(EntityHandle entityHandle, in T value)
            where T : unmanaged, IEntityComponent
        {
            AssertCanAddInputs();
            World.EntityInputQueue.AddInput(Runner.FixedFrame, entityHandle, value);
        }

        internal void AddInput<T>(EntityIndex entityIndex, in T value)
            where T : unmanaged, IEntityComponent =>
            AddInput(entityIndex.ToHandle(ToConcurrent()), value);

        internal SetGroupLookup GetSetGroupLookup(SetId id) => new(SyncSetForRead(id));

        internal EntitySetStorage GetSetForJobScheduling<T>()
            where T : struct, IEntitySet => World.StructuralOps.GetSet(EntitySet<T>.Value);

        internal EntitySetStorage GetSetForJobScheduling(SetId setId) =>
            World.StructuralOps.GetSet(setId);

        internal EntityHandleMap GetEntityHandleMap() => World.EntityQuerier.GetEntityHandleMap();

        internal EntityHandleBuffer GetEntityHandleBufferForJobScheduling(GroupIndex group) =>
            _data->GetHandleBuffer(group);

        // ── For job scheduling: no sync; the scheduler computes the dependencies ──

        internal (ComponentBufferRead<T> buffer, int count) GetBufferReadForJobScheduling<T>(
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent
        {
            var slot = World.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent(slot, typeof(T));
            AssertGroupHasComponent<T>(slot, group);
            var (nb, count) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return (new ComponentBufferRead<T>(nb, slot.Safety), count);
#else
            return (new ComponentBufferRead<T>(nb), count);
#endif
        }

        internal (ComponentBufferWrite<T> buffer, int count) GetBufferWriteForJobScheduling<T>(
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent
        {
            var slot = World.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent(slot, typeof(T));
            AssertGroupHasComponent<T>(slot, group);
            var (nb, count) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return (new ComponentBufferWrite<T>(nb, slot.Safety), count);
#else
            return (new ComponentBufferWrite<T>(nb), count);
#endif
        }

        internal ComponentRead<T> GetComponentReadForJobScheduling<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            var slot = World.ComponentSlots.Get<T>(entityIndex.GroupIndex);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent(slot, typeof(T));
            var buf = World.EntityQuerier.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new(new ComponentBufferRead<T>(buf, slot.Safety), (int)index);
#else
            return new(new ComponentBufferRead<T>(buf), (int)index);
#endif
        }

        internal ComponentWrite<T> GetComponentWriteForJobScheduling<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            var slot = World.ComponentSlots.Get<T>(entityIndex.GroupIndex);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent(slot, typeof(T));
            var buf = World.EntityQuerier.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new(new ComponentBufferWrite<T>(buf, slot.Safety), (int)index);
#else
            return new(new ComponentBufferWrite<T>(buf), (int)index);
#endif
        }

        // The group's array of T, or nothing while the group has not materialized its arrays.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static (NativeBuffer<T> buffer, int count) GetValues<T>(ComponentSlot slot)
            where T : unmanaged, IEntityComponent
        {
            var array = slot.Array;
            if (array == null)
            {
                return (default, 0);
            }

            var buffer = ((IComponentArray<T>)array).GetValues(out var count);
            return (buffer, count);
        }

        // ── Heap ──

        internal bool CanMutateHeap => CanMutateSimulation;

        internal UniqueHeap UniqueHeap => World.HeapAllocator.UniqueHeap;

        internal SharedHeap SharedHeap => World.HeapAllocator.SharedHeap;

        internal NativeSharedHeap NativeSharedHeap => World.HeapAllocator.NativeSharedHeap;

        internal InputNativeUniqueHeap InputNativeUniqueHeap =>
            World.HeapAllocator.InputNativeUniqueHeap;

        internal InputNativeSharedHeap InputNativeSharedHeap =>
            World.HeapAllocator.InputNativeSharedHeap;

        internal InputSharedHeap InputSharedHeap => World.HeapAllocator.InputSharedHeap;

        internal InputUniqueHeap InputUniqueHeap => World.HeapAllocator.InputUniqueHeap;

        internal NativeHeap NativeUniqueChunkStore => World.HeapAllocator.NativeUniqueChunkStore;

        internal ref NativeSharedPtrResolver NativeSharedPtrResolver =>
            ref World.HeapAllocator.NativeSharedHeap.Resolver;

        // Carries the role: a Variable-role resolver fails at Write open in Burst jobs.
        internal ref NativeHeapResolver NativeHeapResolver => ref _state->ChunkStoreResolver;

        // ── Checks ──

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertHeapMainThread()
        {
            TrecsAssert.That(
                UnityThreadHelper.IsMainThread,
                "Heap entry points must be called from the main thread; Accessor {0}",
                DebugName
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertCanMutateHeap()
        {
            AssertHeapMainThread();
            TrecsAssert.That(
                !JobScheduler.HasGlobalReader,
                "Cannot mutate the heap from accessor {0} while a snapshot copy reads its pages: from Presentation, or from a FixedUpdateCompleted handler after the capture.",
                DebugName
            );

            if (CanMutateSimulation)
            {
                return;
            }

            TrecsAssert.That(
                !IsInput,
                "Cannot mutate the persistent heap from input-system accessor {0}. Use an Input pointer type (InputSharedPtr.Alloc, InputNativeSharedPtr.Alloc, InputUniquePtr.Alloc, InputNativeUniquePtr.Alloc) for input-side allocations; mutating persistent heap entries from an input system would land in the deterministic snapshot but not in the input replay log, producing desyncs.",
                DebugName
            );
            TrecsAssert.That(
                false,
                "Cannot mutate the heap from Variable-role accessor {0}. The Trecs heap is simulation state — Alloc, Write, Set, Clone, Acquire, Dispose, and EnsureCapacity are only allowed from Fixed-role or Unrestricted-role accessors. Read access is always allowed. See Accessor Roles in the docs.",
                DebugName
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertCanAddInputsHeap()
        {
            AssertHeapMainThread();
            AssertCanAddInputs();
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertCanAddInputs()
        {
            TrecsAssert.That(
                IsUnrestricted || IsInput,
                "Attempted to use input-only functionality from a non-Input accessor {0}",
                DebugName
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertCanMakeStructuralChanges()
        {
            AssertIsCurrentlyExecutingAccessor();
            TrecsAssert.That(
                CanMutateSimulation,
                "Attempted to modify fixed state from {0} (role {1}). Structural changes require a Fixed-role or Unrestricted-role accessor.",
                DebugName,
                Role
            );
        }

        // A group of a [VariableUpdateOnly] template is render-cadence: Variable, input and
        // Unrestricted roles add, remove and move there, Fixed does not. Other groups: Fixed and
        // Unrestricted only.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertCanMakeStructuralChangesToGroup(GroupIndex group)
        {
            AssertIsCurrentlyExecutingAccessor();
            if (IsUnrestricted)
            {
                return;
            }

            var template = WorldInfo.GetResolvedTemplateForGroup(group);
            if (template.VariableUpdateOnly)
            {
                TrecsAssert.That(
                    !IsFixed,
                    "Cannot modify VUO template {0} from Fixed-role accessor {1}. The template is declared [VariableUpdateOnly], so structural changes (add/remove/move) must come from Variable-role / input-system / Unrestricted-role accessors.",
                    template.DebugName,
                    DebugName
                );
                return;
            }

            TrecsAssert.That(
                IsFixed,
                "Attempted to modify fixed-template state from {0} (role {1}, template {2}). Structural changes on non-VUO templates require a Fixed-role or Unrestricted-role accessor.",
                DebugName,
                Role,
                template.DebugName
            );
        }

        // A Fixed-role query that resolves to a [VariableUpdateOnly] group leaks render-cadence state
        // into the simulation: the predicate is wrong, so reject it rather than filter.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal void AssertNoVariableUpdateOnlyGroupsForFixedRole(ReadOnlyList<GroupIndex> groups)
        {
            if (!IsFixed)
            {
                return;
            }

            for (int i = 0; i < groups.Count; i++)
            {
                var template = WorldInfo.GetResolvedTemplateForGroup(groups[i]);
                TrecsAssert.That(
                    !template.VariableUpdateOnly,
                    "Query from Fixed-role accessor {0} resolved to [VariableUpdateOnly] template {1} (group {2}). VUO templates are render-cadence state and must not be queried from Fixed — narrow the predicate (e.g. add a WithoutTags constraint) or move the query to a Variable / Input system.",
                    DebugName,
                    template.DebugName,
                    groups[i]
                );
            }
        }

        // While a Fixed-role system executes, only its own accessor may touch ECS state.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertIsCurrentlyExecutingAccessor()
        {
            int current = _data->ExecutingAccessorId;
            TrecsAssert.That(
                current == 0 || Id == current,
                "Accessor {0} cannot be used during Fixed-role system execute. Only the currently-executing system's own accessor may touch ECS state — pass the system's WorldAccessor down rather than holding a separate accessor on a service or capturing one from another system.",
                DebugName
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertGroupHasComponent<T>(ComponentSlot slot, GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            TrecsAssert.That(
                slot.Declaration != null,
                "GroupIndex {0} does not contain component {1} (system {2}). The query that resolved this group is missing a constraint that ensures every matched group contains {3}. Add .WithComponents<{4}>() to the query, narrow it via tags/sets, or set MatchByComponents = true on the iteration attribute.",
                group,
                typeof(T),
                DebugName,
                typeof(T),
                typeof(T)
            );
        }

        // [VariableUpdateOnly] components (or all of a VUO template): Variable, input and
        // Unrestricted roles only. Others are simulation state: any role reads, Fixed and
        // Unrestricted write. [Constant] components are set only at entity creation.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertCanWriteComponent(ComponentSlot slot, System.Type component)
        {
            var dec = slot.Declaration;
            // AssertGroupHasComponent reports a missing component.
            if (dec == null)
            {
                return;
            }

            TrecsAssert.That(
                !dec.IsConstant,
                "Cannot write [Constant] component {0} (context {1}). Constant components are immutable after entity creation — set them via the EntityInitializer at AddEntity time instead.",
                component,
                DebugName
            );

            if (IsUnrestricted)
            {
                return;
            }

            TrecsAssert.That(
                !dec.IsInput,
                "Cannot write [Input] component {0} from {1}-role accessor {2}. Input components are externally driven — values must be supplied via World.AddInput<T>(...) inside an [ExecuteIn(SystemPhase.Input)] system so that recording / playback can replay them deterministically.",
                component,
                Role,
                DebugName
            );

            if (IsFixed)
            {
                TrecsAssert.That(
                    !slot.IsVariableUpdateOnly,
                    "Cannot write [VariableUpdateOnly] component {0} from Fixed-role accessor {1} (template {2}{3}). [VariableUpdateOnly] components are render-rate state and can only be touched by Variable-role / Input-system / Unrestricted-role accessors.",
                    component,
                    DebugName,
                    slot.Template.DebugName,
                    slot.Template.VariableUpdateOnly ? " — template-level VUO" : ""
                );
            }
            else
            {
                TrecsAssert.That(
                    slot.IsVariableUpdateOnly,
                    "Cannot write component {0} from {1}-role accessor {2}. Components written outside the Fixed role must be declared [VariableUpdateOnly] on the field or template — they are otherwise treated as simulation state and writing them at render cadence breaks determinism for snapshots and replay.",
                    component,
                    Role,
                    DebugName
                );
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertCanReadComponent(ComponentSlot slot, System.Type component)
        {
            if (!IsFixed || slot.Declaration == null)
            {
                return;
            }

            TrecsAssert.That(
                !slot.IsVariableUpdateOnly,
                "Cannot read [VariableUpdateOnly] component {0} from Fixed-role accessor {1} (template {2}{3}). [VariableUpdateOnly] components carry non-deterministic render-rate state, so reading them from Fixed would let that non-determinism leak into the simulation.",
                component,
                DebugName,
                slot.Template.DebugName,
                slot.Template.VariableUpdateOnly ? " — template-level VUO" : ""
            );
        }

        // Subscriptions at execute time would make state that snapshots cannot hold.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void AssertCanAccessEvents()
        {
            TrecsAssert.That(
                !Runner.IsExecutingSystems,
                "Attempted to use event functionality from system execute method {0}",
                DebugName
            );
        }
    }
}

namespace Trecs.Internal // Unsupported internal APIs
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class WorldAccessorBaseExtensions
    {
        /// <summary>For generated entity callbacks, which run on the main thread.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static unsafe WorldAccessor ToMainThread(this in ConcurrentWorld world)
        {
            world.CheckOnMainThread();
            return new WorldAccessor(world.State);
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ref NativeHeapResolver GetNativeHeapResolver(this WorldAccessor world) =>
            ref world.NativeHeapResolver;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SystemRunner GetSystemRunner(this WorldAccessor world) =>
            world.World.SystemRunner;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntitySubmitter GetEntitySubmitter(this WorldAccessor world) =>
            world.World.EntitySubmitter;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static World GetWorld(this WorldAccessor world) => world.World;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityQuerier GetEntityQuerier(this WorldAccessor world) =>
            world.World.EntityQuerier;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityInputQueue GetEntityInputQueue(this WorldAccessor world) =>
            world.World.EntityInputQueue;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedFixedSystems(this WorldAccessor world) =>
            world.SortedFixedSystems;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedInputSystems(this WorldAccessor world) =>
            world.SortedInputSystems;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedEarlyPresentationSystems(
            this WorldAccessor world
        ) => world.SortedEarlyPresentationSystems;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedPresentationSystems(this WorldAccessor world) =>
            world.SortedPresentationSystems;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedLatePresentationSystems(
            this WorldAccessor world
        ) => world.SortedLatePresentationSystems;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static bool SyncMainThread(
            this WorldAccessor world,
            TypeId componentId,
            GroupIndex group
        ) => world.JobScheduler.SyncMainThread(ResourceId.Component(componentId), group);
    }
}
