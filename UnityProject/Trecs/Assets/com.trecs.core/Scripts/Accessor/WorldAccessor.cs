using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs
{
    /// <summary>
    /// Primary API for interacting with the ECS world. Provides entity lifecycle operations,
    /// component access, queries, event subscriptions, job scheduling, and heap pointer
    /// operations (allocation, read/write, disposal of shared/unique/native pointers).
    /// <para>
    /// <b>Thread Safety:</b> WorldAccessor is <b>main-thread-only</b>. All methods must be called
    /// from the main thread. For job-safe operations, use <see cref="ToNative"/> to obtain a
    /// <see cref="NativeWorldAccessor"/> which provides thread-safe structural operations with
    /// deterministic ordering via sort keys.
    /// </para>
    /// </summary>
    public sealed class WorldAccessor
    {
        readonly World _world;
        readonly SystemRunner _systemRunner;
        readonly SystemEnableState _systemEnableState;
        readonly EcsStructuralOps _structuralOps;
        readonly EntityQuerier _entitiesDb;
        readonly WorldInfo _worldInfo;
        readonly EventsManager _eventsManager;
        readonly Rng _fixedRng;
        readonly Rng _variableRng;
        readonly EntityInputQueue _entityInputQueue;
        readonly AccessorRole _role;
        readonly bool _isInput;
        readonly string _debugName;
        readonly string _createdAtFile;
        readonly int _createdAtLine;
        readonly EcsHeapAllocator _heapAllocator;

        // Into the worlds of the scheduler. -1: not among them yet.
        int _systemWorld = -1;
        NativeHeapResolver _chunkStoreResolver;

        internal IAccessRecorder AccessRecorder;

        // The system that this accessor belongs to, which gets its world event hooks. Null for others.
        internal ISystemInternal System;

        internal WorldAccessor(
            int id,
            World world,
            SystemRunner systemRunnerInfo,
            SystemEnableState systemEnableState,
            EcsHeapAllocator heapAllocator,
            EcsStructuralOps structuralOps,
            EntityQuerier entitiesDb,
            WorldInfo worldInfo,
            EventsManager eventsManager,
            Rng fixedRng,
            Rng variableRng,
            EntityInputQueue entityInputQueue,
            AccessorRole role,
            bool isInput,
            string debugName,
            string createdAtFile,
            int createdAtLine
        )
        {
            _world = world;
            _systemRunner = systemRunnerInfo;
            _systemEnableState = systemEnableState;
            _structuralOps = structuralOps;
            _entitiesDb = entitiesDb;
            _worldInfo = worldInfo;
            _eventsManager = eventsManager;
            _fixedRng = fixedRng;
            _variableRng = variableRng;
            _entityInputQueue = entityInputQueue;
            _role = role;
            _isInput = isInput;
            _debugName = debugName;
            _createdAtFile = createdAtFile ?? string.Empty;
            _createdAtLine = createdAtLine;
            _heapAllocator = heapAllocator;
            _chunkStoreResolver = new NativeHeapResolver(
                in heapAllocator.NativeHeapResolver,
                canMutateHeap: role == AccessorRole.Unrestricted || role == AccessorRole.Fixed
            );

            Id = id;
        }

        /// <summary>
        /// Source file path of the <c>CreateAccessor</c> call that produced
        /// this accessor, captured via <see cref="CallerFilePathAttribute"/>
        /// in DEBUG builds. Empty in release builds and for accessors made
        /// from non-source-tracked callsites (system-owned accessors take
        /// their identity from the system type instead). Editor tooling
        /// surfaces this so users can jump back to where a manual accessor
        /// was created.
        /// </summary>
        public string CreatedAtFile
        {
            get { return _createdAtFile; }
        }

        /// <summary>
        /// Source line of the <c>CreateAccessor</c> callsite. Pairs with
        /// <see cref="CreatedAtFile"/>; <c>0</c> when unavailable.
        /// </summary>
        public int CreatedAtLine
        {
            get { return _createdAtLine; }
        }

        /// <summary>
        /// The <see cref="AccessorRole"/> this accessor was created with — controls
        /// component read/write rules, structural-change rules, and heap-allocation
        /// rules. See <see cref="AccessorRole"/> for the full matrix.
        /// </summary>
        public AccessorRole Role
        {
            get { return _role; }
        }

        bool IsFixed => _role == AccessorRole.Fixed;
        bool IsUnrestricted => _role == AccessorRole.Unrestricted;
        bool IsInput => _isInput;

        public bool IsExecutingSystems
        {
            get { return _systemRunner.IsExecutingSystems; }
        }

        /// <summary>
        /// When true, all updates (fixed, variable, input, presentation) are skipped.
        /// Distinct from <see cref="FixedIsPaused"/>, which only halts the fixed-update phase.
        /// </summary>
        public bool IsPaused
        {
            get { return _systemRunner.IsPaused; }
            set { _systemRunner.IsPaused = value; }
        }

        /// <summary>
        /// When true, the fixed-update phase is halted; variable, input, and presentation
        /// updates continue. Subscribe to changes via
        /// <c>world.Events.OnFixedPauseChanged(cb)</c>.
        /// </summary>
        public bool FixedIsPaused
        {
            get { return _systemRunner.FixedIsPaused; }
            set { _systemRunner.FixedIsPaused = value; }
        }

        /// <summary>
        /// Schedule one fixed-update frame to run on the next host tick, then
        /// resume the paused state. Requires <see cref="FixedIsPaused"/> to be
        /// true. Only fixed frames are steppable — variable frames are driven
        /// by the host update loop.
        /// </summary>
        public void StepFixedFrame()
        {
            _systemRunner.StepFixedFrame();
        }

        /// <summary>
        /// Phase-aware time step. Returns <see cref="FixedDeltaTime"/> in fixed-update systems
        /// or <see cref="VariableDeltaTime"/> in variable-update systems. Throws if called from
        /// an ambiguous context (e.g. a standalone accessor).
        /// </summary>
        public float DeltaTime
        {
            get
            {
                var phaseDefault = GetPhaseDefault();

                if (phaseDefault == PhaseDefault.Fixed)
                {
                    AssertTimeAccessAllowedInFixedPhase(nameof(DeltaTime));
                    return _systemRunner.FixedDeltaTime;
                }

                if (phaseDefault == PhaseDefault.Variable)
                {
                    return _systemRunner.VariableDeltaTime;
                }

                throw TrecsDebugAssert.CreateException(
                    "Cannot access DeltaTime in context {0} - use FixedDeltaTime or VariableDeltaTime explicitly instead",
                    DebugName
                );
            }
        }

        /// <summary>
        /// Phase-aware elapsed simulation time. Returns <see cref="FixedElapsedTime"/> in
        /// fixed-update systems or <see cref="VariableElapsedTime"/> in variable-update systems.
        /// Throws if called from an ambiguous context.
        /// </summary>
        public float ElapsedTime
        {
            get
            {
                var phaseDefault = GetPhaseDefault();

                if (phaseDefault == PhaseDefault.Fixed)
                {
                    AssertTimeAccessAllowedInFixedPhase(nameof(ElapsedTime));
                    return _systemRunner.FixedElapsedTime;
                }

                if (phaseDefault == PhaseDefault.Variable)
                {
                    return _systemRunner.VariableElapsedTime;
                }

                throw TrecsDebugAssert.CreateException(
                    "Cannot access ElapsedTime in context {0} - use FixedElapsedTime or VariableElapsedTime explicitly instead",
                    DebugName
                );
            }
        }

        /// <summary>
        /// Phase-aware deterministic random number generator. Returns <see cref="FixedRng"/>
        /// in fixed-update or <see cref="VariableRng"/> in variable-update systems. Each phase
        /// has an independent stream to preserve determinism.
        /// </summary>
        public Rng Rng
        {
            get
            {
                var phaseDefault = GetPhaseDefault();

                if (phaseDefault == PhaseDefault.Fixed)
                {
                    AssertCanMakeStructuralChanges();
                    return _fixedRng;
                }

                if (phaseDefault == PhaseDefault.Variable)
                {
                    AssertCanAccessVariableData();
                    return _variableRng;
                }

                throw TrecsDebugAssert.CreateException(
                    "Cannot access Rng in context {0} - use FixedRng or VariableRng explicitly instead",
                    DebugName
                );
            }
        }

        /// <summary>
        /// Returns the frame count appropriate to the current phase —
        /// <see cref="FixedFrame"/> in Fixed phase, <see cref="VariableFrame"/> in
        /// Variable phase. Throws if the accessor's phase is ambiguous (e.g.
        /// Unrestricted role) — use the explicit accessors in that case.
        /// </summary>
        public int Frame
        {
            get
            {
                var phaseDefault = GetPhaseDefault();

                if (phaseDefault == PhaseDefault.Fixed)
                {
                    return _systemRunner.FixedFrame;
                }

                if (phaseDefault == PhaseDefault.Variable)
                {
                    AssertCanAccessVariableData();
                    return _systemRunner.VariableFrame;
                }

                throw TrecsDebugAssert.CreateException(
                    "Cannot access Frame in context {0} - use FixedFrame or VariableFrame explicitly instead",
                    DebugName
                );
            }
        }

        /// <summary>
        /// Deterministic RNG seeded for the fixed-update phase. Identical across
        /// record/replay — safe for use in gameplay logic that must reproduce on
        /// replay. Only callable from Fixed or Unrestricted accessors.
        /// </summary>
        public Rng FixedRng
        {
            get
            {
                AssertCanMakeStructuralChanges();
                return _fixedRng;
            }
        }

        /// <summary>
        /// Deterministic RNG seeded for the variable-update phase. Only callable from
        /// Variable or Unrestricted accessors. Not deterministic across record/replay
        /// — use <see cref="FixedRng"/> for replayable randomness.
        /// </summary>
        public Rng VariableRng
        {
            get
            {
                AssertCanAccessVariableData();

                return _variableRng;
            }
        }

        /// <summary>
        /// Human-readable name for this accessor, surfaced in error messages and
        /// editor tooling. System accessors default to the system's type name;
        /// user-created accessors take the name passed to <c>CreateAccessor</c>.
        /// </summary>
        public string DebugName
        {
            get { return _debugName; }
        }

        /// <summary>
        /// Per-world unique integer identifier for this accessor. Stable across
        /// the accessor's lifetime; used internally for access tracking and as a
        /// hash key in tooling.
        /// </summary>
        public int Id { get; }

        /// <summary>
        /// Static metadata about the owning <see cref="World"/> — registered
        /// templates, groups, components, system list. Safe to read from any
        /// phase.
        /// </summary>
        public WorldInfo WorldInfo => _worldInfo;

        /// <summary>Whether there are any outstanding jobs that haven't completed yet.</summary>
        public bool HasOutstandingJobs => JobScheduler.HasOutstandingJobs;

        /// <summary>
        /// Handle for the world's auto-created global entity.
        /// </summary>
        public EntityHandle GlobalEntityHandle => _world.GlobalEntityHandle;

        /// <summary>
        /// Transient index for the world's global entity. Prefer
        /// <see cref="GlobalEntityHandle"/> outside hot loops.
        /// </summary>
        public EntityIndex GlobalEntityIndex => _worldInfo.GlobalEntityIndex;

        /// <summary>
        /// Accumulated wall-clock time delivered by the variable-update phase:
        /// the sum of <see cref="VariableDeltaTime"/>, so scaled by the runner's
        /// time scale and Unity's <c>Time.timeScale</c>. Pausing fixed update,
        /// restoring a snapshot or fast-forwarding never moves it.
        /// Only readable from Variable or Unrestricted accessors — Fixed-phase
        /// code should use <see cref="FixedElapsedTime"/>.
        /// </summary>
        public float VariableElapsedTime
        {
            get
            {
                AssertCanAccessVariableData();

                return _systemRunner.VariableElapsedTime;
            }
        }

        /// <summary>
        /// Configured fixed-update step length, in seconds. Constant per world.
        /// Safe to read from any phase.
        /// </summary>
        public float FixedDeltaTime
        {
            get
            {
                AssertTimeAccessAllowedInFixedPhaseIfInFixedPhase(nameof(FixedDeltaTime));
                return _systemRunner.FixedDeltaTime;
            }
        }

        /// <summary>
        /// Wall-clock delta for the current variable-update frame, in seconds.
        /// Only readable from Variable or Unrestricted accessors.
        /// </summary>
        public float VariableDeltaTime
        {
            get
            {
                AssertCanAccessVariableData();

                return _systemRunner.VariableDeltaTime;
            }
        }

        /// <summary>
        /// Accumulated fixed-step time the simulation has consumed (<c>FixedFrame</c> ×
        /// <see cref="FixedDeltaTime"/>). Advances only by fixed steps, so it is
        /// deterministic across record/replay.
        /// </summary>
        public float FixedElapsedTime
        {
            get
            {
                AssertTimeAccessAllowedInFixedPhaseIfInFixedPhase(nameof(FixedElapsedTime));
                return _systemRunner.FixedElapsedTime;
            }
        }

        /// <summary>
        /// The point on the fixed timeline that this frame shows, as
        /// <see cref="Interpolated{T}"/> values do: between the previous and the
        /// newest fixed state. Advances by <see cref="VariableDeltaTime"/> while
        /// fixed update runs and holds at the newest fixed state while it is
        /// paused. Jumps at a snapshot restore, a fast-forward, and when fixed
        /// update falls behind and drops time. Use it for presentation timed
        /// from fixed-step events. Only readable from Variable or Unrestricted
        /// accessors.
        /// </summary>
        public float InterpolatedFixedElapsedTime
        {
            get
            {
                AssertCanAccessVariableData();
                return _systemRunner.InterpolatedFixedElapsedTime;
            }
        }

        // InterpolatedFixedElapsedTime minus FixedElapsedTime, exact at any
        // elapsed time.
        internal float InterpolationOffset
        {
            get
            {
                AssertCanAccessVariableData();
                return _systemRunner.InterpolationOffset;
            }
        }

        /// <summary>
        /// Number of fixed-update frames the simulation has executed. Deterministic
        /// across record/replay; use as a stable time axis for replayable logic.
        /// </summary>
        public int FixedFrame => _systemRunner.FixedFrame;

        /// <summary>
        /// Number of variable-update frames the host has driven. NOT deterministic
        /// across record/replay — host frame rate is independent of the simulation.
        /// A snapshot restore does not reset it.
        /// Only readable from Variable or Unrestricted accessors.
        /// </summary>
        public int VariableFrame
        {
            get
            {
                AssertCanAccessVariableData();
                return _systemRunner.VariableFrame;
            }
        }

        /// <summary>
        /// Entry point for subscribing to entity lifecycle and frame events
        /// (<c>OnAdded</c>, <c>OnRemoved</c>, <c>OnFixedUpdateCompleted</c>, etc).
        /// </summary>
        public EntityEventsBuilder Events
        {
            get
            {
                AssertCanAccessEvents();
                return _eventsManager.Events(_worldInfo, this, _systemRunner);
            }
        }

        internal World World
        {
            get { return _world; }
        }

        internal IReadOnlyList<int> SortedFixedSystems => _systemRunner.SortedFixedSystems;

        internal IReadOnlyList<int> SortedInputSystems
        {
            get { return _systemRunner.SortedInputSystems; }
        }

        internal IReadOnlyList<int> SortedEarlyPresentationSystems
        {
            get { return _systemRunner.SortedEarlyPresentationSystems; }
        }

        internal IReadOnlyList<int> SortedPresentationSystems
        {
            get { return _systemRunner.SortedPresentationSystems; }
        }

        internal IReadOnlyList<int> SortedLatePresentationSystems
        {
            get { return _systemRunner.SortedLatePresentationSystems; }
        }

        internal RuntimeJobScheduler JobScheduler => _systemRunner.JobScheduler;
        internal WorldSafetyManager SafetyManager => _systemRunner.SafetyManager;

        // Fixed and Unrestricted roles share the gate for simulation-state mutation:
        // entity structural changes (Add/Remove/Move, set ops, SetSystemPaused),
        // heap mutation (Alloc/Write/Set/Clone/Dispose), and the FixedRng stream.
        // Used by ToNative to seed the Burst-job-side AllowSimulationMutation flag,
        // and by AssertCanMakeStructuralChanges for the main-thread structural gate.
        bool CanMutateSimulation => IsUnrestricted || IsFixed;

        /// <summary>
        /// Track an externally-scheduled job (not scheduled through Trecs).
        /// The job will be completed at the next phase boundary.
        /// Optionally chain <c>.Writes</c> / <c>.WritesGlobal</c> to declare component
        /// dependencies so other systems wait when accessing those components.
        /// </summary>
        /// <param name="handle">The externally-scheduled job to track.</param>
        /// <param name="name">
        /// Optional short identifier shown as the per-job <c>"Wait: {name}"</c>
        /// profiling span label inside <c>CompleteAllOutstanding</c>. Defaults to
        /// <c>"ExternalJob"</c>.
        /// </param>
        public ExternalJobTracker TrackExternalJob(JobHandle handle, string name = "ExternalJob")
        {
            JobScheduler.TrackJob(handle, name);
            return new ExternalJobTracker(JobScheduler, _worldInfo, handle, name);
        }

        /// <summary>
        /// Starts every job scheduled so far on the workers now, instead of at the next
        /// interval kick (<see cref="World.SetJobKickInterval"/>). For the end of a system
        /// that schedules heavy jobs, when the systems after it keep the main thread busy.
        /// A kick costs main-thread time, so one after every system is slower than the interval.
        /// Restarts the interval.
        /// </summary>
        public void KickJobs()
        {
            _systemRunner.KickJobs();
        }

        /// <summary>
        /// Ensure it is safe to access a component on the main thread by completing outstanding
        /// jobs that read or write the given component in the given group.
        /// </summary>
        public bool SyncMainThread<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            return JobScheduler.SyncMainThread(ResourceId.Component<T>(), group);
        }

        /// <summary>
        /// Forces immediate processing of all deferred structural changes (adds, removes, moves).
        /// Normally submission happens automatically between system phases; call this only when
        /// you need entities to be visible before the next automatic submission point.
        /// Cannot be called during system execution.
        /// </summary>
        public void Submit()
        {
            TrecsDebugAssert.That(
                !_systemRunner.IsExecutingSystems,
                "WorldAccessor accessor {0} cannot submit entities during system execution",
                DebugName
            );
            _world.Submit();
        }

        /// <summary>
        /// Schedules moving the entity to the partition where the dimension containing
        /// <typeparamref name="T"/> now has <typeparamref name="T"/> as its active
        /// variant. All other dimensions and tags are preserved. For presence/absence
        /// dimensions this sets the tag present; for multi-variant dimensions it
        /// switches the active variant. Throws if <typeparamref name="T"/> is not
        /// declared as a partition variant on the entity's template (via
        /// <see cref="IPartitionedBy{T1}"/> / <see cref="IPartitionedBy{T1, T2}"/>),
        /// or if another SetTag/UnsetTag has already touched the same dimension on
        /// this entity in the current submission.
        /// </summary>
        internal void SetTag<T>(EntityIndex entityIndex)
            where T : struct, ITag
        {
            AssertCanMakeStructuralChangesToGroup(entityIndex.GroupIndex);
            _structuralOps.QueueSetTag(Id, entityIndex, Tag<T>.Value);
        }

        internal void SetTag<T>(EntityHandle entityHandle)
            where T : struct, ITag => SetTag<T>(entityHandle.ToIndex(_world));

        /// <summary>
        /// Schedules clearing <typeparamref name="T"/> from the entity, moving it to
        /// the absent partition of <typeparamref name="T"/>'s presence/absence
        /// dimension. Only valid when <typeparamref name="T"/> is declared via
        /// <see cref="IPartitionedBy{T1}"/> (arity-1 form). For multi-variant
        /// dimensions there is no "absent" partition — use
        /// <see cref="SetTag{T}(EntityIndex)"/> to switch variants instead.
        /// </summary>
        internal void UnsetTag<T>(EntityIndex entityIndex)
            where T : struct, ITag
        {
            AssertCanMakeStructuralChangesToGroup(entityIndex.GroupIndex);
            _structuralOps.QueueUnsetTag(Id, entityIndex, Tag<T>.Value);
        }

        internal void UnsetTag<T>(EntityHandle entityHandle)
            where T : struct, ITag => UnsetTag<T>(entityHandle.ToIndex(_world));

        /// <summary>
        /// Schedules removal of an entity. The removal is deferred until the next entity submission.
        /// </summary>
        internal void RemoveEntity(EntityIndex entityIndex)
        {
            AssertCanMakeStructuralChangesToGroup(entityIndex.GroupIndex);

            _structuralOps.RemoveEntity(entityIndex);

            AccessRecorder?.OnEntityRemoved(_debugName, entityIndex.GroupIndex);
        }

        public void RemoveEntitiesWithTags(TagSet tags)
        {
            var groups = WorldInfo.GetGroupsWithTags(tags);
            foreach (var group in groups)
            {
                AssertCanMakeStructuralChangesToGroup(group);
                var count = CountEntitiesInGroup(group);
                _structuralOps.RemoveAllEntitiesInGroup(group, count);
                AccessRecorder?.OnEntityRemoved(_debugName, group);
            }
        }

        public void RemoveEntitiesWithTags<T1>()
            where T1 : struct, ITag => RemoveEntitiesWithTags(TagSet<T1>.Value);

        public void RemoveEntitiesWithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => RemoveEntitiesWithTags(TagSet<T1, T2>.Value);

        public void RemoveEntitiesWithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => RemoveEntitiesWithTags(TagSet<T1, T2, T3>.Value);

        public void RemoveEntitiesWithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => RemoveEntitiesWithTags(TagSet<T1, T2, T3, T4>.Value);

        internal void RemoveEntity(EntityHandle entityHandle)
        {
            RemoveEntity(entityHandle.ToIndex(_world));
        }

        /// <summary>
        /// NOTE: Get groups list from WorldInfo so that it is cached
        /// </summary>
        public int CountEntitiesInGroups(ReadOnlyList<GroupIndex> groups)
        {
            var totalCount = 0;

            foreach (var group in groups)
            {
                totalCount += _entitiesDb.CountEntitiesInGroup(group);
            }

            return totalCount;
        }

        public int CountEntitiesWithTags(TagSet tags)
        {
            return CountEntitiesInGroups(_worldInfo.GetGroupsWithTags(tags));
        }

        public int CountEntitiesWithTags<T1>()
            where T1 : struct, ITag => CountEntitiesWithTags(TagSet<T1>.Value);

        public int CountEntitiesWithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => CountEntitiesWithTags(TagSet<T1, T2>.Value);

        public int CountEntitiesWithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => CountEntitiesWithTags(TagSet<T1, T2, T3>.Value);

        public int CountEntitiesWithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => CountEntitiesWithTags(TagSet<T1, T2, T3, T4>.Value);

        /// <summary>
        /// Creates a new entity in the group identified by the given tags and returns an
        /// <see cref="EntityInitializer"/> for setting initial component values. The entity is
        /// not visible to queries until the next entity submission
        /// </summary>
        public EntityInitializer AddEntity(
            TagSet tags,
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
        {
            var group = _worldInfo.GetSingleGroupWithTags(tags);

            AssertCanMakeStructuralChangesToGroup(group);

            var initializer = _structuralOps.AddEntity(group, callerFile, callerLine);

            AccessRecorder?.OnEntityAdded(_debugName, group);

            return initializer;
        }

        public EntityInitializer AddEntity<T1>(
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
            where T1 : struct, ITag => AddEntity(TagSet<T1>.Value, callerFile, callerLine);

        public EntityInitializer AddEntity<T1, T2>(
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
            where T1 : struct, ITag
            where T2 : struct, ITag => AddEntity(TagSet<T1, T2>.Value, callerFile, callerLine);

        public EntityInitializer AddEntity<T1, T2, T3>(
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => AddEntity(TagSet<T1, T2, T3>.Value, callerFile, callerLine);

        public EntityInitializer AddEntity<T1, T2, T3, T4>(
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag =>
            AddEntity(TagSet<T1, T2, T3, T4>.Value, callerFile, callerLine);

        public int CountEntitiesInGroup(GroupIndex group)
        {
            return _entitiesDb.CountEntitiesInGroup(group);
        }

        public int CountAllEntities()
        {
            int total = 0;
            foreach (var group in _worldInfo.AllGroups)
            {
                total += _entitiesDb.CountEntitiesInGroup(group);
            }
            return total;
        }

        // ── Warmup ────────────────────────────────────────────────────
        // Per-group component-array slots are normally lazy: the first
        // AddEntity into a group triggers the IComponentArray allocations,
        // which keeps world startup cheap even when templates declare many
        // partitions. The Warmup* methods let callers opt back into the
        // eager behavior — either world-wide or for specific hot groups —
        // when they'd rather pay the allocation cost up front than at
        // first-add time.

        /// <summary>
        /// Eagerly materializes the component-array slots for <paramref name="group"/>
        /// and grows each to hold at least <paramref name="initialCapacity"/> entities.
        /// Safe to call multiple times; capacities only grow.
        /// </summary>
        public void Warmup(GroupIndex group, int initialCapacity = 1)
        {
            TrecsDebugAssert.That(!group.IsNull, "Cannot warm up null group");
            TrecsDebugAssert.That(initialCapacity >= 0, "initialCapacity must be non-negative");
            var template = _worldInfo.GetResolvedTemplateForGroup(group);
            _structuralOps.WarmupGroup(group, initialCapacity, template.ComponentBuilders);
        }

        /// <summary>
        /// Warms up every group whose tag set contains <paramref name="tags"/>
        /// — i.e. every group an entity added with these tags could land in
        /// after the resolver picks a partition. <paramref name="initialCapacity"/>
        /// is per-group. Throws if no groups match.
        /// </summary>
        public void Warmup(TagSet tags, int initialCapacity = 1)
        {
            var groups = _worldInfo.GetGroupsWithTags(tags);
            TrecsDebugAssert.That(groups.Count > 0, "No groups found for tags {0}", tags);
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

        /// <summary>
        /// Warms up every group in the world — matches the pre-0.x eager-allocation
        /// behavior. Call this from setup code if you'd rather pay the allocation
        /// cost up front than at first-entity time.
        /// </summary>
        public void WarmupAllGroups(int initialCapacityPerGroup = 1)
        {
            foreach (var group in _worldInfo.AllGroups)
            {
                Warmup(group, initialCapacityPerGroup);
            }
        }

        public ComponentBufferAccessor<T> ComponentBuffer<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            return new ComponentBufferAccessor<T>(this, group);
        }

        internal ComponentAccessor<T> Component<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            return new ComponentAccessor<T>(this, entityIndex);
        }

        internal ComponentAccessor<T> Component<T>(EntityHandle entityHandle)
            where T : unmanaged, IEntityComponent
        {
            return new ComponentAccessor<T>(this, entityHandle.ToIndex(_entitiesDb));
        }

        internal bool TryComponent<T>(
            EntityIndex entityIndex,
            out ComponentAccessor<T> componentRef
        )
            where T : unmanaged, IEntityComponent
        {
            SyncAndRecordRead<T>(entityIndex.GroupIndex);
            if (_entitiesDb.TryQueryEntitiesAndIndex<T>(entityIndex, out _, out _))
            {
                componentRef = new ComponentAccessor<T>(this, entityIndex);
                return true;
            }
            componentRef = default;
            return false;
        }

        internal bool TryComponent<T>(
            EntityHandle entityHandle,
            out ComponentAccessor<T> componentRef
        )
            where T : unmanaged, IEntityComponent
        {
            return TryComponent<T>(entityHandle.ToIndex(_entitiesDb), out componentRef);
        }

        /// <summary>
        /// Returns a <see cref="ComponentAccessor{T}"/> for the global (singleton) entity.
        /// Use this for world-wide state that isn't tied to any specific entity.
        /// </summary>
        public ComponentAccessor<T> GlobalComponent<T>()
            where T : unmanaged, IEntityComponent
        {
            return Component<T>(_worldInfo.GlobalEntityIndex);
        }

        public QueryBuilder Query()
        {
            return new QueryBuilder(this);
        }

        /// <summary>
        /// Pre-reserve a batch of EntityHandles on the main thread for use in parallel jobs.
        /// Must be called before job scheduling, not from within a job.
        /// Uses a two-phase algorithm: drains the recycled free list first, then bulk-allocates
        /// fresh sequential IDs. Much faster than individual ClaimId calls.
        /// </summary>
        public NativeArray<EntityHandle> ReserveEntityHandles(int count, Allocator allocator)
        {
            return _structuralOps.BatchClaimIds(count, allocator);
        }

        /// <summary>
        /// Returns a Burst-compatible <see cref="NativeWorldAccessor"/> for use in parallel jobs.
        /// Bundles entity lifecycle operations (add/remove/move), set mutations, entity
        /// reference resolution, and shared pointer resolution. The thread index is managed internally.
        /// <para>
        /// Structural operations (Add/Remove/SetTag/UnsetTag) and set mutations on the returned
        /// accessor are only allowed from <see cref="AccessorRole.Fixed"/> /
        /// <see cref="AccessorRole.Unrestricted"/> roles, including against
        /// <see cref="VariableUpdateOnlyAttribute"/> templates — VUO templates can
        /// only have entities added / removed via the main-thread path, not via jobs.
        /// Read-only operations (entity reference resolution, shared pointer
        /// resolution) are available from any context.
        /// </para>
        /// </summary>
        public NativeWorldAccessor ToNative() =>
            _structuralOps.GetNativeWorldAccessor(Id, CanMutateSimulation, GetNativeTick());

        NativeWorldTickInfo GetNativeTick()
        {
            var phase = GetPhaseDefault();
            float dt;
            float et;

            if (phase == PhaseDefault.Fixed && _systemRunner.AssertNoTimeInFixedPhase)
            {
                // Burst jobs can't throw, so we poison DeltaTime/ElapsedTime with NaN
                // to make any arithmetic that reads them produce visibly broken output.
                dt = float.NaN;
                et = float.NaN;
            }
            else
            {
                dt =
                    phase == PhaseDefault.Fixed ? _systemRunner.FixedDeltaTime
                    : phase == PhaseDefault.Variable ? _systemRunner.VariableDeltaTime
                    : 0f;
                et =
                    phase == PhaseDefault.Fixed ? _systemRunner.FixedElapsedTime
                    : phase == PhaseDefault.Variable ? _systemRunner.VariableElapsedTime
                    : 0f;
            }

            // Frame mirrors the phase-aware WorldAccessor.Frame: VariableFrame only
            // crosses into a job scheduled from the variable phase. Fixed-phase and
            // phase-less (Unrestricted) accessors get the deterministic FixedFrame so
            // a job never reads the non-deterministic variable counter behind a Fixed
            // accessor's back. FixedFrame is always exposed since it has no phase gate.
            var frame =
                phase == PhaseDefault.Variable
                    ? _systemRunner.VariableFrame
                    : _systemRunner.FixedFrame;

            return new NativeWorldTickInfo(
                deltaTime: dt,
                elapsedTime: et,
                frame: frame,
                fixedFrame: _systemRunner.FixedFrame
            );
        }

        /// <summary>
        /// Returns a lazy-sync gateway for an entity set registered on the
        /// WorldBuilder via AddSet&lt;T&gt;(). The returned <see cref="SetAccessor{T}"/>
        /// selects the timing mode:
        /// <list type="bullet">
        ///   <item><description><c>.DeferredAdd</c> / <c>.DeferredRemove</c> / <c>.DeferredClear</c> — queue for next submission (no sync).</description></item>
        ///   <item><description><c>.Read</c> — synchronous read view (syncs writers once at acquisition).</description></item>
        ///   <item><description><c>.Write</c> — synchronous read+write view (syncs all jobs once at acquisition).</description></item>
        /// </list>
        /// Cache the inner view (<c>.Read</c> / <c>.Write</c>) for repeated access in tight loops.
        /// </summary>
        public SetAccessor<T> Set<T>()
            where T : struct, IEntitySet
        {
            return new SetAccessor<T>(this);
        }

        /// <summary>
        /// Returns an untyped gateway for a set referenced by runtime <see cref="SetId"/>.
        /// Use the typed <see cref="Set{T}"/> overload when the set type is known at compile time —
        /// this overload is intended for tooling and editor code that handles sets generically.
        /// </summary>
        public SetByIdAccessor Set(SetId setId)
        {
            return new SetByIdAccessor(this, setId);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal NativeSetDeferredQueues GetSetDeferredQueues(SetId setId)
        {
            AssertCanMakeStructuralChanges();
            return _structuralOps.GetDeferredQueues(setId);
        }

        internal void ClearSet(SetId setId)
        {
            GetSetCollection(setId).Clear();
        }

        /// <summary>
        /// Returns a read-only lookup view for any set.
        /// Outstanding job writes are synced and flushed first.
        /// Used internally by query iterators for unified set iteration.
        /// </summary>
        internal SetGroupLookup GetSetGroupLookup(SetId id)
        {
            SyncSetForRead(id);
            return new SetGroupLookup(_structuralOps.GetSet(id));
        }

        /// <summary>
        /// Enqueues an input component value for the next fixed-update frame. Only callable from
        /// <see cref="SystemPhase.Input"/> systems. The value is applied to the entity's
        /// <see cref="InputAttribute"/> component at the start of the next fixed-update tick.
        /// </summary>
        internal void AddInput<T>(EntityHandle entityHandle, in T value)
            where T : unmanaged, IEntityComponent
        {
            AssertCanAddInputsSystem();

            _entityInputQueue.AddInput(_systemRunner.FixedFrame, entityHandle, value);
        }

        internal void AddInput<T>(EntityIndex entityIndex, in T value)
            where T : unmanaged, IEntityComponent
        {
            AssertCanAddInputsSystem();

            _entityInputQueue.AddInput(
                _systemRunner.FixedFrame,
                entityIndex.ToHandle(_entitiesDb),
                value
            );
        }

        internal NativeComponentBufferRead<T> GetBufferRead<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent<T>(slot);
            SyncAndRecordRead<T>(group);
            AssertGroupHasComponent<T>(slot, group);
            var (nb, _) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeComponentBufferRead<T>(nb, slot.Safety);
#else
            return new NativeComponentBufferRead<T>(nb);
#endif
        }

        internal NativeComponentBufferWrite<T> GetBufferWrite<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent<T>(slot);
            SyncAndRecord<T>(group);
            AssertGroupHasComponent<T>(slot, group);
            var (nb, _) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeComponentBufferWrite<T>(nb, slot.Safety);
#else
            return new NativeComponentBufferWrite<T>(nb);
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

        [Conditional("DEBUG")]
        void AssertGroupHasComponent<T1>(GroupIndex group)
            where T1 : unmanaged, IEntityComponent
        {
            AssertGroupHasComponent<T1>(_world.ComponentSlots.Get<T1>(group), group);
        }

        [Conditional("DEBUG")]
        void AssertGroupHasComponent<T1>(ComponentSlot slot, GroupIndex group)
            where T1 : unmanaged, IEntityComponent
        {
            TrecsDebugAssert.That(
                slot.Declaration != null,
                "GroupIndex {0} does not contain component {1} (system {2}). The query that resolved this group is missing a constraint that ensures every matched group contains {3}. Add .WithComponents<{4}>() to the query, narrow it via tags/sets, or set MatchByComponents = true on the iteration attribute.",
                group,
                typeof(T1),
                DebugName,
                typeof(T1),
                typeof(T1)
            );
        }

        // Component access rules — see docs/advanced/heap-allocation-rules.md
        // for the full matrix. In short:
        //   - [VariableUpdateOnly] components are render-only territory: only
        //     Variable-role / input-system / Unrestricted-role accessors may
        //     read or write them.
        //   - A template declared [VariableUpdateOnly] propagates VUO to every
        //     component on it: same rules apply.
        //   - Non-[VariableUpdateOnly] components are simulation state: any
        //     accessor may read, only Fixed-role (or Unrestricted-role) may write.
        //   - [Constant] components are immutable after entity creation.
        //     Init-time writes go through EntityInitializer.SetRawImpl, which
        //     bypasses this path; any write that reaches GetBufferWrite /
        //     GetComponentWrite is therefore post-creation and illegal.
        [Conditional("DEBUG")]
        void AssertCanWriteComponent<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            AssertCanWriteComponent<T>(_world.ComponentSlots.Get<T>(group));
        }

        [Conditional("DEBUG")]
        void AssertCanWriteComponent<T>(ComponentSlot slot)
            where T : unmanaged, IEntityComponent => AssertCanWriteComponent(slot, typeof(T));

        [Conditional("DEBUG")]
        void AssertCanWriteComponent(ComponentSlot slot, System.Type component)
        {
            var template = slot.Template;
            var dec = slot.Declaration;

            // AssertGroupHasComponent reports the missing-component case with a
            // better message; skip rather than asserting twice.
            if (dec == null)
            {
                return;
            }

            TrecsDebugAssert.That(
                !dec.IsConstant,
                "Cannot write [Constant] component {0} (context {1}). Constant components are immutable after entity creation — set them via the EntityInitializer at AddEntity time instead.",
                component,
                DebugName
            );

            if (IsUnrestricted)
            {
                return;
            }

            TrecsDebugAssert.That(
                !dec.IsInput,
                "Cannot write [Input] component {0} from {1}-role accessor {2}. Input components are externally driven — values must be supplied via World.AddInput<T>(...) inside an [ExecuteIn(SystemPhase.Input)] system so that recording / playback can replay them deterministically.",
                component,
                _role,
                DebugName
            );

            if (IsFixed)
            {
                TrecsDebugAssert.That(
                    !slot.IsVariableUpdateOnly,
                    "Cannot write [VariableUpdateOnly] component {0} from Fixed-role accessor {1} (template {2}{3}). [VariableUpdateOnly] components are render-rate state and can only be touched by Variable-role / Input-system / Unrestricted-role accessors.",
                    component,
                    DebugName,
                    template.DebugName,
                    template.VariableUpdateOnly ? " — template-level VUO" : ""
                );
            }
            else
            {
                TrecsDebugAssert.That(
                    slot.IsVariableUpdateOnly,
                    "Cannot write component {0} from {1}-role accessor {2}. Components written outside the Fixed role must be declared [VariableUpdateOnly] on the field or template — they are otherwise treated as simulation state and writing them at render cadence breaks determinism for snapshots and replay.",
                    component,
                    _role,
                    DebugName
                );
            }
        }

        // While a Fixed-role system is executing, only its own accessor may
        // touch ECS state. Unrestricted-role accessors and other-system
        // accessors are both rejected — they scramble debug attribution by
        // recording access under the wrong DebugName, and Unrestricted-role
        // accessors smuggle in non-deterministic state. The SystemRunner tracks the
        // currently-executing Fixed accessor's id; it leaves the tracker
        // at 0 outside Fixed execute, in which case this assertion is a
        // no-op.
        [Conditional("DEBUG")]
        void AssertIsCurrentlyExecutingAccessor()
        {
            var currentId = _systemRunner.CurrentlyExecutingAccessorId;
            if (currentId == 0)
            {
                return;
            }

            TrecsDebugAssert.That(
                Id == currentId,
                "Accessor {0} cannot be used during Fixed-role system execute. Only the currently-executing system's own accessor may touch ECS state — pass the system's WorldAccessor down rather than holding a separate accessor on a service or capturing one from another system.",
                DebugName
            );
        }

        [Conditional("DEBUG")]
        void AssertCanReadComponent<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            // Only Fixed-role gets gated on reads — all other roles
            // (Variable / None) and input-system accessors read everything.
            // None implies !IsFixed, so the one check covers both.
            if (!IsFixed)
            {
                return;
            }

            AssertCanReadComponent<T>(_world.ComponentSlots.Get<T>(group));
        }

        [Conditional("DEBUG")]
        void AssertCanReadComponent<T>(ComponentSlot slot)
            where T : unmanaged, IEntityComponent => AssertCanReadComponent(slot, typeof(T));

        [Conditional("DEBUG")]
        void AssertCanReadComponent(ComponentSlot slot, System.Type component)
        {
            if (!IsFixed || slot.Declaration == null)
            {
                return;
            }

            var template = slot.Template;
            TrecsDebugAssert.That(
                !slot.IsVariableUpdateOnly,
                "Cannot read [VariableUpdateOnly] component {0} from Fixed-role accessor {1} (template {2}{3}). [VariableUpdateOnly] components carry non-deterministic render-rate state, so reading them from Fixed would let that non-determinism leak into the simulation.",
                component,
                DebugName,
                template.DebugName,
                template.VariableUpdateOnly ? " — template-level VUO" : ""
            );
        }

        // ForJobScheduling variants — exposed to source-generated code via the
        // public extension methods in Trecs.Internal.JobGenSchedulingExtensions.
        // Skip SyncMainThread because the caller uses RuntimeJobScheduler
        // to compute dependencies and track the job handle instead.

        internal (NativeComponentBufferRead<T> buffer, int count) GetBufferReadForJobScheduling<T>(
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent<T>(slot);
            AssertGroupHasComponent<T>(slot, group);
            var (nb, count) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return (new NativeComponentBufferRead<T>(nb, slot.Safety), count);
#else
            return (new NativeComponentBufferRead<T>(nb), count);
#endif
        }

        internal (
            NativeComponentBufferWrite<T> buffer,
            int count
        ) GetBufferWriteForJobScheduling<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(group);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent<T>(slot);
            AssertGroupHasComponent<T>(slot, group);
            var (nb, count) = GetValues<T>(slot);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return (new NativeComponentBufferWrite<T>(nb, slot.Safety), count);
#else
            return (new NativeComponentBufferWrite<T>(nb), count);
#endif
        }

        internal NativeComponentRead<T> GetComponentReadForJobScheduling<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(entityIndex.GroupIndex);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent<T>(slot);
            var buf = _entitiesDb.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new(new NativeComponentBufferRead<T>(buf, slot.Safety), (int)index);
#else
            return new(new NativeComponentBufferRead<T>(buf), (int)index);
#endif
        }

        internal NativeComponentWrite<T> GetComponentWriteForJobScheduling<T>(
            EntityIndex entityIndex
        )
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(entityIndex.GroupIndex);
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent<T>(slot);
            var buf = _entitiesDb.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new(new NativeComponentBufferWrite<T>(buf, slot.Safety), (int)index);
#else
            return new(new NativeComponentBufferWrite<T>(buf), (int)index);
#endif
        }

        internal SystemWorld ToSystemWorld()
        {
            AssertIsCurrentlyExecutingAccessor();
            return UpdateSystemWorld();
        }

        /// <summary>With the time of now.</summary>
        internal SystemWorld UpdateSystemWorld()
        {
            if (_systemWorld < 0)
            {
                _systemWorld = JobScheduler.Calls.AddWorld(this);
            }

            JobScheduler.Data.Worlds.ElementAt(_systemWorld).SetTick(GetNativeTick());
            return new SystemWorld(JobScheduler, _systemWorld);
        }

        // The role rules hold for the life of the accessor, so the caller keeps the column.
        /// <param name="group">Null: the global entity's group.</param>
        internal int GetAccessColumn(GroupIndex group, TypeId component, bool isWrite)
        {
            TrecsAssert.That(
                TypeIdReverseLookup.TryGetTypeFromId(component, out var type),
                "No template declares the component"
            );
            if (group.IsNull)
            {
                group = _worldInfo.GlobalGroup;
            }

            var slot = _world.ComponentSlots.Get(component, group);
            if (isWrite)
            {
                AssertCanWriteComponent(slot, type);
            }
            else
            {
                AssertCanReadComponent(slot, type);
            }

            int column = JobScheduler.Data.Table.Find(ComponentTypeIndex.Of(component), group);
            TrecsAssert.That(
                column != ComponentTable.NoColumn,
                "Group {0} has no component {1}",
                group,
                type
            );
            return column;
        }

        // The role rules hold for the life of the accessor, so a plan checks them once.
        internal int GetColumnForJobPlan<T>(GroupIndex group, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var slot = _world.ComponentSlots.Get<T>(group);
            if (isWrite)
            {
                AssertCanWriteComponent<T>(slot);
            }
            else
            {
                AssertCanReadComponent<T>(slot);
            }

            return _world.ComponentSlots.GetColumn<T>(group);
        }

        internal EventsManager EventsManager => _eventsManager;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SyncAndRecord<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            if (_systemRunner.JobScheduler.HasOutstandingJobs)
            {
                var synced = _systemRunner.JobScheduler.SyncMainThread(
                    ResourceId.Component<T>(),
                    group
                );
#if DEBUG && !TRECS_IS_PROFILING
                if (synced && _systemRunner.WarnOnJobSyncPoints)
                {
                    _world.Log.Warning(
                        "Sync point in '{0}': main-thread write access to {1} in group {2} completed outstanding jobs. "
                            + "Consider reordering systems to avoid this.",
                        _debugName,
                        typeof(T).Name,
                        group
                    );
                }
#endif
            }
            AccessRecorder?.OnComponentAccess(
                _debugName,
                group,
                TypeId<T>.Value,
                isReadOnly: false
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SyncAndRecordRead<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent
        {
            if (_systemRunner.JobScheduler.HasOutstandingJobs)
            {
                var synced = _systemRunner.JobScheduler.SyncMainThreadForRead(
                    ResourceId.Component<T>(),
                    group
                );
#if DEBUG && !TRECS_IS_PROFILING
                if (synced && _systemRunner.WarnOnJobSyncPoints)
                {
                    _world.Log.Warning(
                        "Sync point in '{0}': main-thread read access to {1} in group {2} completed outstanding writer job. "
                            + "Consider reordering systems to avoid this.",
                        _debugName,
                        typeof(T).Name,
                        group
                    );
                }
#endif
            }
            AccessRecorder?.OnComponentAccess(_debugName, group, TypeId<T>.Value, isReadOnly: true);
        }

        internal NativeComponentRead<T> GetComponentRead<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            AssertIsCurrentlyExecutingAccessor();
            AssertCanReadComponent<T>(entityIndex.GroupIndex);
            SyncAndRecordRead<T>(entityIndex.GroupIndex);
            var buf = _entitiesDb.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            var safety = SafetyManager.GetReadHandle(
                ResourceId.Component<T>(),
                entityIndex.GroupIndex
            );
            return new(new NativeComponentBufferRead<T>(buf, safety), (int)index);
#else
            return new(new NativeComponentBufferRead<T>(buf), (int)index);
#endif
        }

        internal NativeComponentWrite<T> GetComponentWrite<T>(EntityIndex entityIndex)
            where T : unmanaged, IEntityComponent
        {
            AssertIsCurrentlyExecutingAccessor();
            AssertCanWriteComponent<T>(entityIndex.GroupIndex);
            SyncAndRecord<T>(entityIndex.GroupIndex);
            var buf = _entitiesDb.QueryEntitiesAndIndex<T>(entityIndex, out var index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            var safety = SafetyManager.GetWriteHandle(
                ResourceId.Component<T>(),
                entityIndex.GroupIndex
            );
            return new(new NativeComponentBufferWrite<T>(buf, safety), (int)index);
#else
            return new(new NativeComponentBufferWrite<T>(buf), (int)index);
#endif
        }

        internal EntitySetStorage GetSetDirect(EntitySet entitySet)
        {
            return _structuralOps.GetSet(entitySet);
        }

        /// <summary>
        /// Returns a set reference for job scheduling (no sync).
        /// Used by generated scheduling code to avoid unnecessary sync points.
        /// </summary>
        internal EntitySetStorage GetSetForJobScheduling<T>()
            where T : struct, IEntitySet
        {
            return _structuralOps.GetSet(EntitySet<T>.Value);
        }

        internal EntitySetStorage GetSetForJobScheduling(SetId setId)
        {
            return _structuralOps.GetSet(setId);
        }

        /// <summary>
        /// Sync outstanding writer jobs for this set, then flush their buffered writes.
        /// Use this before reading set data on the main thread.
        /// </summary>
        internal void SyncSetForRead(SetId setId)
        {
            var setCollection = _structuralOps.GetSet(setId);

            if (_systemRunner.JobScheduler.HasOutstandingJobs)
            {
                var resourceId = ResourceId.Set(setId);
                var registered = setCollection._registeredGroups;
                for (int i = 0; i < registered.Length; i++)
                {
                    _systemRunner.JobScheduler.SyncMainThreadForRead(resourceId, registered[i]);
                }
            }

            setCollection.FlushJobWrites();
        }

        /// <summary>
        /// Sync ALL outstanding jobs (readers and writers) for this set, then flush
        /// buffered writes. Use this before mutating set data on the main thread.
        /// </summary>
        internal void SyncSetForWrite(SetId setId)
        {
            AssertCanMakeStructuralChanges();
            var setCollection = _structuralOps.GetSet(setId);

            if (_systemRunner.JobScheduler.HasOutstandingJobs)
            {
                var resourceId = ResourceId.Set(setId);
                var registered = setCollection._registeredGroups;
                for (int i = 0; i < registered.Length; i++)
                {
                    _systemRunner.JobScheduler.SyncMainThread(resourceId, registered[i]);
                }
            }

            setCollection.FlushJobWrites();
        }

        internal EntitySetStorage GetSetCollection(SetId setId)
        {
            return _structuralOps.GetSet(setId);
        }

        internal EntityHandleMap GetEntityHandleMap()
        {
            return _entitiesDb.GetEntityHandleMap();
        }

        internal NativeEntityHandleBuffer GetEntityHandleBufferForJobScheduling(GroupIndex group)
        {
            return JobScheduler.Data.GetHandleBuffer(group);
        }

        /// <summary>
        /// Returns the registry entry for every system in this world, in registration
        /// order. The returned list is stable for the lifetime of the world; indices
        /// match <see cref="SystemEntry.DeclarationIndex"/> and can be used with
        /// <see cref="SetSystemEnabled"/> / <see cref="SetSystemPaused"/>. Use this to
        /// build custom groupings (e.g. "all systems matching some game tag") that
        /// drive enable / pause calls.
        /// </summary>
        public IReadOnlyList<SystemEntry> GetSystems()
        {
            return _systemRunner.Systems;
        }

        /// <summary>
        /// <b>Deterministic</b> pause / resume. Paused state IS in snapshots and recordings —
        /// it survives save / restore and replays the same way every time. Use this for
        /// gameplay pause: pause menus, networked freeze frames, anything that's part of
        /// "the game state".
        /// <para>
        /// For non-deterministic toggles (editor inspector, recording-replay input silencing,
        /// debug menus), use <see cref="SetSystemEnabled"/> with an
        /// <see cref="EnableChannel"/> instead.
        /// </para>
        /// <para>
        /// Must be called from a context that can mutate deterministic state — i.e. from a
        /// fixed-update system, a reactive event handler, or initialization. Calling from a
        /// variable / input system would change the simulation behind the recording's back.
        /// </para>
        /// </summary>
        public void SetSystemPaused(int systemIndex, bool paused)
        {
            AssertCanMakeStructuralChanges();
            _systemEnableState.SetSystemPaused(systemIndex, paused);
        }

        /// <summary>
        /// Returns whether the system at <paramref name="systemIndex"/> is currently paused
        /// (deterministic, see <see cref="SetSystemPaused"/>).
        /// </summary>
        public bool IsSystemPaused(int systemIndex)
        {
            return _systemEnableState.IsSystemPaused(systemIndex);
        }

        /// <summary>
        /// <b>Non-deterministic</b> on / off toggle for a system, scoped to a
        /// <see cref="EnableChannel"/>. Channel state is ephemeral — NOT in snapshots, NOT
        /// in recordings, NOT replayed. Use this for editor toggles, recording-replay input
        /// silencing, debug menus, and anything else that's host-side configuration rather
        /// than game state.
        /// <para>
        /// A system runs only when ALL channels have it enabled AND it is not paused via
        /// <see cref="SetSystemPaused"/>. Multiple channels are AND-combined so independent
        /// callers (editor inspector + replay system) can disable the same system without
        /// stepping on each other's state.
        /// </para>
        /// </summary>
        public void SetSystemEnabled(int systemIndex, EnableChannel channel, bool enabled)
        {
            AssertCanAccessVariableData();
            _systemEnableState.SetSystemEnabled(systemIndex, channel, enabled);
        }

        /// <summary>
        /// Returns whether the given <paramref name="channel"/> currently has the system
        /// enabled (non-deterministic, see <see cref="SetSystemEnabled"/>).
        /// </summary>
        public bool IsSystemEnabled(int systemIndex, EnableChannel channel)
        {
            return _systemEnableState.IsSystemEnabled(systemIndex, channel);
        }

        /// <summary>
        /// Returns true iff the system would run on the next tick — i.e. no
        /// <see cref="EnableChannel"/> has it disabled and it is not paused.
        /// Convenience for debug UIs and tests that want a single "is this system
        /// actually live" query.
        /// </summary>
        public bool IsSystemEffectivelyEnabled(int systemIndex)
        {
            return _systemEnableState.IsSystemEffectivelyEnabled(systemIndex);
        }

        // ── Heap properties ─────────────────────────────────────────
        // Formerly on HeapAccessor; folded in so pointer types can take
        // WorldAccessor directly without an intermediate accessor class.

        internal bool CanMutateHeap => IsUnrestricted || IsFixed;

        internal UniqueHeap UniqueHeap => _heapAllocator.UniqueHeap;

        internal SharedHeap SharedHeap => _heapAllocator.SharedHeap;

        /// <summary>
        /// The world's shared <see cref="Trecs.BlobCache"/>. Most game code reaches the
        /// cache through <see cref="SharedPtr{T}"/> / <see cref="NativeSharedPtr{T}"/>;
        /// this accessor is for code that needs to talk to the cache directly — async
        /// preload, non-ECS anchoring.
        /// </summary>
        public BlobCache BlobCache => _heapAllocator.SharedHeap.BlobCache;

        internal NativeSharedHeap NativeSharedHeap => _heapAllocator.NativeSharedHeap;

        internal InputNativeUniqueHeap InputNativeUniqueHeap =>
            _heapAllocator.InputNativeUniqueHeap;

        internal InputNativeSharedHeap InputNativeSharedHeap =>
            _heapAllocator.InputNativeSharedHeap;

        internal InputSharedHeap InputSharedHeap => _heapAllocator.InputSharedHeap;

        internal InputUniqueHeap InputUniqueHeap => _heapAllocator.InputUniqueHeap;

        internal NativeHeap NativeUniqueChunkStore => _heapAllocator.NativeUniqueChunkStore;

        /// <summary>
        /// Job-safe resolver for <see cref="NativeSharedPtr{T}"/> dereferences inside
        /// Burst-compiled job structs. Copy by-value into the job's fields; the resolver
        /// stays valid for the duration of the job.
        /// </summary>
        internal ref NativeSharedPtrResolver NativeSharedPtrResolver
        {
            get { return ref _heapAllocator.NativeSharedHeap.Resolver; }
        }

        /// <summary>
        /// Job-safe resolver for <see cref="NativeUniquePtr{T}"/> and
        /// <see cref="TrecsList{T}"/> dereferences inside Burst-compiled job structs.
        /// Backed by the shared <see cref="NativeHeap"/>; the per-allocation
        /// TypeId tag carries which heap owns the slot, so a single resolver covers
        /// every native-heap pointer type.
        ///
        /// <para>Carries this accessor's role: a Variable-role resolver fails fast
        /// at Write-open time inside Burst jobs (Read access is unaffected).</para>
        /// </summary>
        internal ref NativeHeapResolver NativeHeapResolver
        {
            get { return ref _chunkStoreResolver; }
        }

        // ── Heap assertions ────────────────────────────────────────
        // Centralized main-thread gate for managed heap operations. Every
        // Alloc / Write-open path on a pointer type routes through
        // AssertCanAddInputsHeap or AssertCanMutateHeap below, both of which
        // call into this.
        [Conditional("DEBUG")]
        internal void AssertHeapMainThread()
        {
            TrecsDebugAssert.That(
                UnityThreadHelper.IsMainThread,
                "Heap entry points must be called from the main thread; " + "Accessor {0}",
                _debugName
            );
        }

        [Conditional("DEBUG")]
        internal void AssertCanMutateHeap()
        {
            AssertHeapMainThread();
            TrecsDebugAssert.That(
                !JobScheduler.HasGlobalReader,
                "Cannot mutate the heap from accessor {0} while a snapshot copy reads its pages: from Presentation, or from a FixedUpdateCompleted handler after the capture.",
                _debugName
            );

            if (IsUnrestricted || IsFixed)
            {
                return;
            }

            if (IsInput)
            {
                TrecsDebugAssert.That(
                    false,
                    "Cannot mutate the persistent heap from input-system accessor {0}. Use an Input pointer type (InputSharedPtr.Alloc, InputNativeSharedPtr.Alloc, InputUniquePtr.Alloc, InputNativeUniquePtr.Alloc) for input-side allocations; mutating persistent heap entries from an input system would land in the deterministic snapshot but not in the input replay log, producing desyncs.",
                    _debugName
                );
            }
            else
            {
                TrecsDebugAssert.That(
                    false,
                    "Cannot mutate the heap from Variable-role accessor {0}. The Trecs heap is simulation state — Alloc, Write, Set, Clone, Acquire, Dispose, and EnsureCapacity are only allowed from Fixed-role or Unrestricted-role accessors. Read access is always allowed. See Accessor Roles in the docs.",
                    _debugName
                );
            }
        }

        [Conditional("DEBUG")]
        internal void AssertCanAddInputsHeap()
        {
            AssertHeapMainThread();
            TrecsDebugAssert.That(
                IsUnrestricted || IsInput,
                "Attempted to use input-only functionality from a non-Input accessor {0}",
                _debugName
            );
        }

        [Conditional("DEBUG")]
        void AssertCanAddInputsSystem()
        {
            TrecsDebugAssert.That(
                IsUnrestricted || IsInput,
                "Attempted to use input-only functionality from a non-Input accessor {0}",
                DebugName
            );
        }

        [Conditional("DEBUG")]
        internal void AssertCanMakeStructuralChanges()
        {
            AssertIsCurrentlyExecutingAccessor();

            // Unrestricted-role accessors bypass; otherwise structural changes
            // require a Fixed-role accessor regardless of whether systems
            // are currently executing. Fixed services that init/teardown
            // world state run their structural ops at construction or in
            // Initialize and stay deterministic; reactive observers fire
            // during submission with the registering system's accessor;
            // both are Fixed-role so this rule lets them through. Variable
            // and input-system service accessors don't get a "we're
            // between frames" loophole — that's a footgun. Init-time
            // setup that touches mixed state should use AccessorRole.Unrestricted.
            TrecsDebugAssert.That(
                CanMutateSimulation,
                "Attempted to modify fixed state from {0} (role {1}). Structural changes require a Fixed-role or Unrestricted-role accessor.",
                DebugName,
                _role
            );
        }

        // A Fixed-role accessor that resolves a query to one or more
        // VUO-template groups is leaking render-cadence state into the
        // simulation. Reject at query construction time rather than
        // silently filtering — silent filters hide the underlying bug
        // (the predicate was wrong, not the iteration count). Shared
        // between QueryBuilder and SparseQueryBuilder.
        [Conditional("DEBUG")]
        internal void AssertNoVariableUpdateOnlyGroupsForFixedRole(ReadOnlyList<GroupIndex> groups)
        {
            if (!IsFixed)
            {
                return;
            }

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                var template = _worldInfo.GetResolvedTemplateForGroup(group);
                TrecsDebugAssert.That(
                    !template.VariableUpdateOnly,
                    "Query from Fixed-role accessor {0} resolved to [VariableUpdateOnly] template {1} (group {2}). VUO templates are render-cadence state and must not be queried from Fixed — narrow the predicate (e.g. add a WithoutTags constraint) or move the query to a Variable / Input system.",
                    DebugName,
                    template.DebugName,
                    group
                );
            }
        }

        // Per-group structural-change rule. The "default" group is sim
        // state and Fixed/Unrestricted-only (per AssertCanMakeStructuralChanges
        // above). A [VariableUpdateOnly] template flips that: its groups
        // are render-cadence so Variable-role, input-system, and
        // Unrestricted-role accessors may add / remove / move entities there,
        // while Fixed
        // is rejected outright (Fixed must not touch VUO state at all).
        [Conditional("DEBUG")]
        internal void AssertCanMakeStructuralChangesToGroup(GroupIndex group)
        {
            AssertIsCurrentlyExecutingAccessor();

            if (IsUnrestricted)
            {
                return;
            }

            var template = _worldInfo.GetResolvedTemplateForGroup(group);

            if (template.VariableUpdateOnly)
            {
                TrecsDebugAssert.That(
                    !IsFixed,
                    "Cannot modify VUO template {0} from Fixed-role accessor {1}. The template is declared [VariableUpdateOnly], so structural changes (add/remove/move) must come from Variable-role / input-system / Unrestricted-role accessors.",
                    template.DebugName,
                    DebugName
                );
                return;
            }

            TrecsDebugAssert.That(
                IsFixed,
                "Attempted to modify fixed-template state from {0} (role {1}, template {2}). Structural changes on non-VUO templates require a Fixed-role or Unrestricted-role accessor.",
                DebugName,
                _role,
                template.DebugName
            );
        }

        [Conditional("DEBUG")]
        void AssertCanAccessEvents()
        {
            // Subscriptions must happen during initialize, not execute
            // (execute-time subscriptions create unserializable state)
            TrecsDebugAssert.That(
                !_systemRunner.IsExecutingSystems,
                "Attempted to use event functionality from system execute method {0}",
                DebugName
            );
        }

        [Conditional("DEBUG")]
        void AssertCanAccessVariableData()
        {
            TrecsDebugAssert.That(
                IsUnrestricted || !IsFixed,
                "Attempted to use variable-update functionality from Fixed-role accessor {0}",
                DebugName
            );
        }

        void AssertTimeAccessAllowedInFixedPhase(string memberName)
        {
            TrecsDebugAssert.That(
                !_systemRunner.AssertNoTimeInFixedPhase,
                "Cannot access {0} in the fixed-update phase when WorldSettings.AssertNoTimeInFixedPhase is enabled. "
                    + "Wall-time values are not part of the deterministic simulation contract - use FixedFrame as a tick counter instead. (Context: {1})",
                memberName,
                DebugName
            );
        }

        void AssertTimeAccessAllowedInFixedPhaseIfInFixedPhase(string memberName)
        {
            if (GetPhaseDefault() == PhaseDefault.Fixed)
            {
                AssertTimeAccessAllowedInFixedPhase(memberName);
            }
        }

        PhaseDefault GetPhaseDefault()
        {
            if (!_systemRunner.IsExecutingSystems)
            {
                return PhaseDefault.None;
            }

            if (IsFixed)
            {
                return PhaseDefault.Fixed;
            }

            return PhaseDefault.Variable;
        }

        enum PhaseDefault
        {
            Fixed,
            Variable,
            None,
        }
    }
}

namespace Trecs.Internal // Unsupported internal APIs
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class WorldAccessorBaseExtensions
    {
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ref NativeHeapResolver GetNativeHeapResolver(this WorldAccessor world)
        {
            return ref world.NativeHeapResolver;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SystemRunner GetSystemRunner(this WorldAccessor world)
        {
            return world.World.GetSystemRunner();
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntitySubmitter GetEntitySubmitter(this WorldAccessor world)
        {
            return world.World.GetEntitySubmitter();
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static World GetWorld(this WorldAccessor world)
        {
            return world.World;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityQuerier GetEntityQuerier(this WorldAccessor world)
        {
            return world.World.GetEntityQuerier();
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityInputQueue GetEntityInputQueue(this WorldAccessor world)
        {
            return world.World.GetEntityInputQueue();
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedFixedSystems(this WorldAccessor world)
        {
            return world.SortedFixedSystems;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedInputSystems(this WorldAccessor world)
        {
            return world.SortedInputSystems;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedEarlyPresentationSystems(this WorldAccessor world)
        {
            return world.SortedEarlyPresentationSystems;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedPresentationSystems(this WorldAccessor world)
        {
            return world.SortedPresentationSystems;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<int> GetSortedLatePresentationSystems(this WorldAccessor world)
        {
            return world.SortedLatePresentationSystems;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static bool SyncMainThread(
            this WorldAccessor world,
            TypeId componentId,
            GroupIndex group
        )
        {
            return world.JobScheduler.SyncMainThread(ResourceId.Component(componentId), group);
        }
    }
}
