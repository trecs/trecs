using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace Trecs
{
    /// <summary>
    /// Main-thread access to the world, from C# and from Burst: what a system has as its World, and
    /// what jobs get scheduled with. Members that reach managed state compile in C# only. For jobs:
    /// <see cref="ToConcurrent"/>. Valid as long as the world lives.
    /// </summary>
    public readonly unsafe partial struct WorldAccessor
    {
        readonly JobSchedulerData* _data;
        readonly AccessorState* _state;

        internal WorldAccessor(RuntimeJobScheduler scheduler, int index)
        {
            _data = (JobSchedulerData*)Unsafe.AsPointer(ref scheduler.Data);
            _state = _data->Worlds[index].State;
        }

        internal WorldAccessor(AccessorState* state)
        {
            _data = state->Scheduler;
            _state = state;
        }

        public static implicit operator ConcurrentWorld(WorldAccessor world) =>
            world.ToConcurrent();

        internal int Index => _state->SchedulerIndex;

        public bool IsCreated => _data != null;

        public int Id => _state->AccessorId;

        /// <summary>
        /// Controls component read/write rules, structural-change rules and heap rules. See
        /// <see cref="AccessorRole"/>.
        /// </summary>
        public AccessorRole Role =>
            _state->IsFixed != 0 ? AccessorRole.Fixed
            : (_state->Flags & AccessorFlags.AllowSimulationMutation) != 0
                ? AccessorRole.Unrestricted
            : AccessorRole.Variable;

        /// <summary>True while the world runs the Execute methods of its systems.</summary>
        public bool IsExecutingSystems => _data->Time.IsExecutingSystems != 0;

        public bool HasOutstandingJobs => _data->Tracker.OutstandingCount > 0;

        /// <summary>
        /// Phase-aware time step. Returns <see cref="FixedDeltaTime"/> for fixed accessors and
        /// <see cref="VariableDeltaTime"/> for other accessors while systems execute, or 0 outside
        /// systems. Throws in the fixed phase when <see cref="WorldSettings.AssertNoTimeInFixedPhase"/>
        /// is enabled.
        /// </summary>
        public float DeltaTime
        {
            get
            {
                CheckFixedTimeAllowed();
                return ToConcurrent().DeltaTime;
            }
        }

        /// <summary>
        /// Phase-aware elapsed time. Returns <see cref="FixedElapsedTime"/> for fixed accessors and
        /// <see cref="VariableElapsedTime"/> for other accessors while systems execute, or 0 outside
        /// systems. Throws in the fixed phase when <see cref="WorldSettings.AssertNoTimeInFixedPhase"/>
        /// is enabled.
        /// </summary>
        public float ElapsedTime
        {
            get
            {
                CheckFixedTimeAllowed();
                return ToConcurrent().ElapsedTime;
            }
        }

        /// <summary>
        /// Frame count of the accessor's phase while systems execute (<see cref="FixedFrame"/> for
        /// fixed accessors, <see cref="VariableFrame"/> for other accessors), or
        /// <see cref="FixedFrame"/> outside systems.
        /// </summary>
        public int Frame => ToConcurrent().Frame;

        /// <summary>
        /// Number of fixed-update frames the simulation has executed. Deterministic
        /// across record/replay; use as a stable time axis for replayable logic.
        /// </summary>
        public int FixedFrame => _data->Time.FixedFrame;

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
                ToConcurrent().AssertCanUseVariableData();
                return _data->Time.VariableFrame;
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
                CheckFixedTimeAllowed();
                return _data->Time.FixedDeltaTime;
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
                CheckFixedTimeAllowed();
                return _data->Time.FixedElapsedTime;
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
                ToConcurrent().AssertCanUseVariableData();
                return _data->Time.VariableDeltaTime;
            }
        }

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
                ToConcurrent().AssertCanUseVariableData();
                return _data->Time.VariableElapsedTime;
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
                ToConcurrent().AssertCanUseVariableData();
                return _data->Time.FixedElapsedTime + _data->Time.InterpolationOffset;
            }
        }

        internal float InterpolationOffset => _data->Time.InterpolationOffset;

        /// <summary>
        /// Transient index for the world's global entity. Prefer
        /// <see cref="GlobalEntityHandle"/> outside hot loops.
        /// </summary>
        public EntityIndex GlobalEntityIndex => new(0, _data->Facts.Global);

        /// <summary>
        /// Handle for the world's auto-created global entity.
        /// </summary>
        public EntityHandle GlobalEntityHandle => GlobalEntityIndex.ToHandle(ToConcurrent());

        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        void CheckFixedTimeAllowed()
        {
            ref var time = ref _data->Time;
            if (
                !(time.IsExecutingSystems == 0 || _state->IsFixed == 0 || time.PoisonFixedTime == 0)
            )
                throw new InvalidOperationException(
                    "Cannot read wall time in the fixed-update phase when WorldSettings.AssertNoTimeInFixedPhase is enabled. Use FixedFrame as a tick counter instead."
                );
        }

        internal ref JobSchedulerData Data => ref *_data;

        public ConcurrentWorld ToConcurrent() => new(_state, isOnMainThread: false);

        public QueryBuilder Query() => new(this, default);

        /// <summary>
        /// Returns a <see cref="ComponentAccessor{T}"/> for the global (singleton) entity.
        /// Use this for world-wide state that isn't tied to any specific entity.
        /// </summary>
        public ComponentAccessor<T> GlobalComponent<T>()
            where T : unmanaged, IEntityComponent => new(this, _data->Facts.Global, 0);

        /// <inheritdoc cref="EntityIndex.Component{T}(WorldAccessor)"/>
        public ComponentAccessor<T> Component<T>(EntityIndex entity)
            where T : unmanaged, IEntityComponent => new(this, entity.GroupIndex, entity.Index);

        public ComponentBufferAccessor<T> ComponentBuffer<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => new(this, group);

        /// <inheritdoc cref="EntityHandle.Component{T}(WorldAccessor)"/>
        public ComponentAccessor<T> Component<T>(EntityHandle entity)
            where T : unmanaged, IEntityComponent => Component<T>(entity.ToIndex(ToConcurrent()));

        /// <inheritdoc cref="EntityIndex.TryComponent{T}(WorldAccessor, out ComponentAccessor{T})"/>
        public bool TryComponent<T>(EntityIndex entity, out ComponentAccessor<T> component)
            where T : unmanaged, IEntityComponent
        {
            int column = _data->GetAccessColumn(
                Index,
                entity.GroupIndex,
                TypeId<T>.Value,
                isWrite: false
            );
            if (
                column == ComponentTable.NoColumn
                || (uint)entity.Index >= (uint)_data->Table[column].Count
            )
            {
                component = default;
                return false;
            }

            component = Component<T>(entity);
            return true;
        }

        /// <inheritdoc cref="EntityHandle.TryComponent{T}(WorldAccessor, out ComponentAccessor{T})"/>
        public bool TryComponent<T>(EntityHandle entity, out ComponentAccessor<T> component)
            where T : unmanaged, IEntityComponent
        {
            if (!entity.TryToIndex(ToConcurrent(), out var index))
            {
                component = default;
                return false;
            }

            return TryComponent(index, out component);
        }

        /// <summary>
        /// The job completes at the next phase boundary, like one that Trecs scheduled. Declare
        /// what it reads and writes on the result, so later access waits for it.
        /// </summary>
        public ExternalJobTracker TrackExternalJob(JobHandle handle)
        {
            var job = new PendingJob { Handle = handle };
            _data->Tracker.Track(job);
            return new ExternalJobTracker(this, job);
        }

        public bool GroupHasTag<T>(GroupIndex group)
            where T : struct, ITag => _data->Facts.HasTag(group, TypeId<T>.Value.Value);

        public bool GroupHasComponent<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent =>
            _data->Table.Find(TypeId<T>.Value, group) != ComponentTable.NoColumn;

        public int CountEntitiesInGroup(GroupIndex group)
        {
            int column = _data->Table.FindFirst(group);
            return column == ComponentTable.NoColumn ? 0 : _data->Table[column].Count;
        }

        public int CountAllEntities()
        {
            int count = 0;
            for (int g = 0; g < _data->Facts.Count; g++)
            {
                count += CountEntitiesInGroup(GroupIndex.FromIndex(g));
            }

            return count;
        }

        /// <summary>
        /// The entity gets its handle now. The adds of one accessor keep the order of the calls.
        /// Submit checks that each component without a default got a value.
        /// </summary>
        public EntityInitializer AddEntity(TagSet tags) => ToConcurrent().AddEntity(tags);

        public EntityInitializer AddEntity<T1>()
            where T1 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1>());

        public EntityInitializer AddEntity<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2>());

        public EntityInitializer AddEntity<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3>());

        public EntityInitializer AddEntity<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3, T4>());

        public int CountEntitiesWithTags(TagSet tags) => Query().WithTags(tags).Count();

        public int CountEntitiesWithTags<T1>()
            where T1 : struct, ITag => Query().WithTags<T1>().Count();

        public int CountEntitiesWithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => Query().WithTags<T1, T2>().Count();

        public int CountEntitiesWithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => Query().WithTags<T1, T2, T3>().Count();

        public int CountEntitiesWithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => Query().WithTags<T1, T2, T3, T4>().Count();

        /// <summary>
        /// Phase-aware deterministic random number generator. Returns <see cref="FixedRng"/>
        /// in fixed-update or <see cref="VariableRng"/> in variable-update systems. Each phase
        /// has an independent stream to preserve determinism.
        /// </summary>
        public ref Rng Rng
        {
            get
            {
                var world = ToConcurrent();
                CheckHasPhase(world);
                if (world.CanMutateSimulation)
                {
                    return ref _data->FixedRng;
                }

                return ref _data->VariableRng;
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckHasPhase(in ConcurrentWorld world)
        {
            if (world.CanMutateSimulation == world.CanUseVariableData)
                throw new InvalidOperationException(
                    "An Unrestricted-role accessor has no phase: use FixedRng or VariableRng"
                );
        }

        /// <summary>
        /// Deterministic RNG seeded for the fixed-update phase. Identical across
        /// record/replay — safe for use in gameplay logic that must reproduce on
        /// replay. Only callable from Fixed or Unrestricted accessors.
        /// </summary>
        public ref Rng FixedRng
        {
            get
            {
                ToConcurrent().AssertStructuralChangesAllowed();
                return ref _data->FixedRng;
            }
        }

        /// <summary>
        /// Deterministic RNG seeded for the variable-update phase. Only callable from
        /// Variable or Unrestricted accessors. Not deterministic across record/replay
        /// — use <see cref="FixedRng"/> for replayable randomness.
        /// </summary>
        public ref Rng VariableRng
        {
            get
            {
                ToConcurrent().AssertCanUseVariableData();
                return ref _data->VariableRng;
            }
        }

        /// <summary>Removes, at the next submission, every entity that has the tags.</summary>
        public void RemoveEntitiesWithTags(TagSet tags) => RemoveEntities(Query().WithTags(tags));

        public void RemoveEntitiesWithTags<T1>()
            where T1 : struct, ITag => RemoveEntities(Query().WithTags<T1>());

        public void RemoveEntitiesWithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => RemoveEntities(Query().WithTags<T1, T2>());

        public void RemoveEntitiesWithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => RemoveEntities(Query().WithTags<T1, T2, T3>());

        public void RemoveEntitiesWithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => RemoveEntities(Query().WithTags<T1, T2, T3, T4>());

        void RemoveEntities(in QueryBuilder query)
        {
            var world = ToConcurrent();
            var groups = query.GroupRange();
            CheckRemoveGroups(world, groups);
            for (int g = groups.start; g < groups.end; g++)
            {
                var group = _data->Groups[g];
                int count =
                    group.CountColumn == ComponentTable.NoColumn
                        ? 0
                        : _data->Table[group.CountColumn].Count;
                for (int i = 0; i < count; i++)
                {
                    world.RemoveEntityUnchecked(new EntityIndex(i, group.Group));
                }
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckRemoveGroups(in ConcurrentWorld world, UnityEngine.RangeInt groups)
        {
            world.CheckExecutingAccessor();
            for (int g = groups.start; g < groups.end; g++)
            {
                world.CheckCanChangeStructure(_data->Groups[g].Group.Index);
            }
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
            where T : struct, IEntitySet => new(this);

        /// <summary>
        /// Returns an untyped gateway for a set referenced by runtime <see cref="SetId"/>.
        /// Use the typed <see cref="Set{T}"/> overload when the set type is known at compile time —
        /// this overload is intended for tooling and editor code that handles sets generically.
        /// </summary>
        public SetByIdAccessor Set(SetId setId) => new(this, setId);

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
            ToConcurrent().AssertStructuralChangesAllowed();
            _data->EnableBits.SetPaused(systemIndex, paused);
        }

        /// <summary>
        /// Returns whether the system at <paramref name="systemIndex"/> is currently paused
        /// (deterministic, see <see cref="SetSystemPaused"/>).
        /// </summary>
        public bool IsSystemPaused(int systemIndex) => _data->EnableBits.IsPaused(systemIndex);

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
            ToConcurrent().AssertCanUseVariableData();
            _data->EnableBits.SetEnabled(systemIndex, channel, enabled);
        }

        /// <summary>
        /// Returns whether the given <paramref name="channel"/> currently has the system
        /// enabled (non-deterministic, see <see cref="SetSystemEnabled"/>).
        /// </summary>
        public bool IsSystemEnabled(int systemIndex, EnableChannel channel) =>
            _data->EnableBits.IsEnabled(systemIndex, channel);

        /// <summary>
        /// Returns true iff the system would run on the next tick — i.e. no
        /// <see cref="EnableChannel"/> has it disabled and it is not paused.
        /// Convenience for debug UIs and tests that want a single "is this system
        /// actually live" query.
        /// </summary>
        public bool IsSystemEffectivelyEnabled(int systemIndex) =>
            _data->EnableBits.IsEffectivelyEnabled(systemIndex);

        // Waits for the jobs that write the set, then takes in what they added and removed.
        internal EntitySetStorage SyncSetForRead(SetId id) => SyncSet(id, isWrite: false);

        // Also waits for the jobs that read the set.
        internal EntitySetStorage SyncSetForWrite(SetId id)
        {
            ToConcurrent().AssertStructuralChangesAllowed();
            return SyncSet(id, isWrite: true);
        }

        EntitySetStorage SyncSet(SetId id, bool isWrite)
        {
            bool found = _data->Sets.TryGetValue(id, out var set);
            if (!found)
                ThrowSetMissing(id.Value);
            ref var tracker = ref _data->Tracker;
            if (tracker.OutstandingCount > 0)
            {
                int resource = ResourceId.Set(id).Value;
                var groups = set._registeredGroups;
                for (int i = 0; i < groups.Length; i++)
                {
                    int slot = tracker.GetSlot(resource, groups[i]);
                    if (isWrite)
                    {
                        tracker.CompleteForWrite(slot);
                    }
                    else
                    {
                        tracker.CompleteForRead(slot);
                    }
                }
            }

            set.FlushJobWrites();
            return set;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowSetMissing(int set) =>
            throw new InvalidOperationException(
                $"The world has no set {set}: add it with WorldBuilder.AddSet"
            );

        // Group null: the globals. False: the group lacks the component.
        internal bool TrackComponent<T>(in PendingJob job, GroupIndex group, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            int column = _data->GetAccessColumn(Index, group, TypeId<T>.Value, isWrite);
            if (column == ComponentTable.NoColumn)
            {
                return false;
            }

            if (isWrite)
            {
                _data->Tracker.TrackWrite(job, column);
            }
            else
            {
                _data->Tracker.TrackRead(job, column);
            }

            return true;
        }

        internal void TrackComponent<T>(in PendingJob job, TagSet tags, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var query = Query().WithTags(tags);
            var groups = _data->Queries[_data->GetQuery(Index, query.Terms)];
            for (int i = groups.start; i < groups.end; i++)
            {
                TrackComponent<T>(job, _data->Groups[i].Group, isWrite);
            }
        }

        /// <summary>
        /// For source-generated code: registers an entity callback that runs in Burst, for the groups
        /// of <paramref name="query"/>.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public EntityCallbackSubscription RegisterCallback<T>(
            in QueryBuilder query,
            int priority,
            EntityCallbackEvents events,
            in T callback
        )
            where T : unmanaged, IEntityCallback
        {
            int type = JobType<T>.Index;
            CheckCallbackTypeRegistered(type);
            int found = _data->GetQuery(Index, query.Terms);
            int plan = _data->GetPlan(
                new JobPlanKey
                {
                    World = Index,
                    JobType = type,
                    Query = found,
                }
            );

            int size = UnsafeUtility.SizeOf<T>();
            var copy = UnsafeUtility.Malloc(size, 16, Allocator.Persistent);
            *(T*)copy = callback;
            ref var registry = ref _data->Callbacks;
            var subscription = registry.AddRecord(
                new EntityCallbackRecord
                {
                    World = Index,
                    JobType = type,
                    Plan = plan,
                    Data = copy,
                    Size = size,
                }
            );
            var groups = _data->Queries[found];
            for (int i = groups.start; i < groups.end; i++)
            {
                registry.AddEntry(
                    events,
                    _data->Groups[i].Group,
                    i - groups.start,
                    priority,
                    subscription.Record
                );
            }

            return subscription;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckCallbackTypeRegistered(int type)
        {
            if (type <= 0)
                throw new InvalidOperationException(
                    "Unity registers entity callback types at load, but not a generic one that no code names"
                );
        }

        internal void RemoveCallback(in EntityCallbackSubscription subscription) =>
            _data->Callbacks.Remove(subscription);

        /// <summary>
        /// For source-generated code: registers hook <paramref name="hook"/> of this world's system
        /// for <paramref name="worldEvent"/>.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public EntityCallbackSubscription RegisterEventHook(
            int hook,
            WorldEvent worldEvent,
            int priority
        )
        {
            var subscription = _data->Callbacks.AddRecord(
                new EntityCallbackRecord
                {
                    IsSystemHook = 1,
                    World = Index,
                    Hook = hook,
                }
            );
            AddEventHook(subscription, worldEvent, priority);
            return subscription;
        }

        /// <summary>For source-generated code: the hook of <paramref name="subscription"/> also runs for <paramref name="worldEvent"/>.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public void AddEventHook(
            in EntityCallbackSubscription subscription,
            WorldEvent worldEvent,
            int priority
        ) =>
            _data->Callbacks.AddEntry(
                EntityCallbackRegistry.Channel(worldEvent),
                0,
                priority,
                subscription.Record
            );
    }

    /// <summary>
    /// What <see cref="WorldAccessor.TrackExternalJob"/> returns: declares the components of the
    /// job, as <see cref="ExternalJobTracker"/> does.
    /// </summary>
    public readonly struct ExternalJobTracker
    {
        readonly WorldAccessor _world;
        readonly PendingJob _job;

        internal ExternalJobTracker(WorldAccessor world, PendingJob job)
        {
            _world = world;
            _job = job;
        }

        public ExternalJobTracker ReadsGlobal<T>()
            where T : unmanaged, IEntityComponent =>
            Group<T>(_world.Data.Facts.Global, isWrite: false);

        public ExternalJobTracker WritesGlobal<T>()
            where T : unmanaged, IEntityComponent =>
            Group<T>(_world.Data.Facts.Global, isWrite: true);

        public ExternalJobTracker Reads<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Group<T>(group, isWrite: false);

        public ExternalJobTracker Writes<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Group<T>(group, isWrite: true);

        /// <summary>Groups of the tags that lack the component are skipped.</summary>
        public ExternalJobTracker Reads<T>(TagSet tags)
            where T : unmanaged, IEntityComponent
        {
            _world.TrackComponent<T>(_job, tags, isWrite: false);
            return this;
        }

        /// <inheritdoc cref="Reads{T}(TagSet)"/>
        public ExternalJobTracker Writes<T>(TagSet tags)
            where T : unmanaged, IEntityComponent
        {
            _world.TrackComponent<T>(_job, tags, isWrite: true);
            return this;
        }

        ExternalJobTracker Group<T>(GroupIndex group, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            bool found = _world.TrackComponent<T>(_job, group, isWrite);
            if (!found)
                ThrowGroupLacksComponent(group.Index);
            return this;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowGroupLacksComponent(int group) =>
            throw new InvalidOperationException($"Group {group} lacks the component");
    }

    /// <summary>
    /// Like <see cref="ComponentAccessor{T}"/>, for Burst code on the main thread: waits for the
    /// jobs that use the component.
    /// </summary>
    public readonly struct ComponentAccessor<T>
        where T : unmanaged, IEntityComponent
    {
        readonly WorldAccessor _world;

        // Null: the global entity's group.
        readonly GroupIndex _group;
        readonly int _index;

        internal ComponentAccessor(WorldAccessor world, GroupIndex group, int index)
        {
            _world = world;
            _group = group;
            _index = index;
        }

        public ref readonly T Read
        {
            get
            {
                ref var data = ref _world.Data;
                int column = FindColumn(isWrite: false);
                data.CompleteForAccess(_world.Index, column, isWrite: false);
                return ref GetValue(column);
            }
        }

        public ref T Write
        {
            get
            {
                ref var data = ref _world.Data;
                int column = FindColumn(isWrite: true);
                data.CompleteForAccess(_world.Index, column, isWrite: true);
                return ref GetValue(column);
            }
        }

        int FindColumn(bool isWrite)
        {
            int column = _world.Data.GetAccessColumn(
                _world.Index,
                _group,
                TypeId<T>.Value,
                isWrite
            );
            CheckEntityColumn(column);
            return column;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckEntityColumn(int column)
        {
            if (column == ComponentTable.NoColumn)
                throw new InvalidOperationException(
                    "The entity lacks the component, or this system may not use it"
                );
        }

        ref T GetValue(int column)
        {
            ref var values = ref _world.Data.Table[column];
            CheckEntityIndex(_index, values.ReadableCount);
            return ref values.Values.Reinterpret<T>()[_index];
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal static void CheckEntityIndex(int index, int count)
        {
            if ((uint)index >= (uint)count)
                throw new InvalidOperationException(
                    $"Entity index {index} is past the end of its group, which has {count} entities"
                );
        }
    }

    /// <summary>
    /// Like <see cref="ComponentBufferAccessor{T}"/>, for Burst code on the main thread: waits for
    /// the jobs that use the component in the group.
    /// </summary>
    public readonly struct ComponentBufferAccessor<T>
        where T : unmanaged, IEntityComponent
    {
        readonly WorldAccessor _world;
        readonly GroupIndex _group;

        internal ComponentBufferAccessor(WorldAccessor world, GroupIndex group)
        {
            _world = world;
            _group = group;
        }

        public GroupIndex GroupIndex => _group;

        public ComponentBufferRead<T> Read
        {
            get
            {
                int column = FindColumn(isWrite: false);
                ref var data = ref _world.Data;
                data.CompleteForAccess(_world.Index, column, isWrite: false);
                ref var values = ref data.Table[column];
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new ComponentBufferRead<T>(values.Values.Reinterpret<T>(), values.Safety);
#else
                return new ComponentBufferRead<T>(values.Values.Reinterpret<T>());
#endif
            }
        }

        public ComponentBufferWrite<T> Write
        {
            get
            {
                int column = FindColumn(isWrite: true);
                ref var data = ref _world.Data;
                data.CompleteForAccess(_world.Index, column, isWrite: true);
                ref var values = ref data.Table[column];
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new ComponentBufferWrite<T>(values.Values.Reinterpret<T>(), values.Safety);
#else
                return new ComponentBufferWrite<T>(values.Values.Reinterpret<T>());
#endif
            }
        }

        int FindColumn(bool isWrite)
        {
            int column = _world.Data.GetAccessColumn(
                _world.Index,
                _group,
                TypeId<T>.Value,
                isWrite
            );
            CheckGroupColumn(column);
            return column;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckGroupColumn(int column)
        {
            if (column == ComponentTable.NoColumn)
                throw new InvalidOperationException(
                    "The group lacks the component, or this system may not use it"
                );
        }
    }
}
