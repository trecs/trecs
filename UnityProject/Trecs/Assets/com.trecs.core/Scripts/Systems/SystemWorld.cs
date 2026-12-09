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
    /// A <see cref="WorldAccessor"/> for Burst code on the main thread: what a system that is a
    /// struct has as its World, and what jobs get scheduled with. A WorldAccessor converts to it.
    /// Valid as long as the world lives.
    /// </summary>
    public readonly unsafe partial struct SystemWorld
    {
        readonly JobSchedulerData* _data;

        internal readonly int Index;

        internal SystemWorld(RuntimeJobScheduler scheduler, int index)
        {
            _data = (JobSchedulerData*)Unsafe.AsPointer(ref scheduler.Data);
            Index = index;
        }

        public bool IsCreated => _data != null;

        /// <summary>For C# only, such as in OnReady and OnShutdown. Null: not created.</summary>
        public WorldAccessor Accessor =>
            IsCreated
                ? ((RuntimeJobScheduler)GCHandle.FromIntPtr(_data->Scheduler).Target).GetWorld(
                    Index
                )
                : null;

        /// <inheritdoc cref="WorldAccessor.DeltaTime"/>
        public float DeltaTime => _data->Worlds.ElementAt(Index).DeltaTime;

        /// <inheritdoc cref="WorldAccessor.ElapsedTime"/>
        public float ElapsedTime => _data->Worlds.ElementAt(Index).ElapsedTime;

        /// <inheritdoc cref="WorldAccessor.Frame"/>
        public int Frame => _data->Worlds.ElementAt(Index).Frame;

        /// <inheritdoc cref="WorldAccessor.FixedFrame"/>
        public int FixedFrame => _data->Time.FixedFrame;

        /// <inheritdoc cref="WorldAccessor.VariableFrame"/>
        public int VariableFrame
        {
            get
            {
                Native.AssertCanUseVariableData();
                return _data->Time.VariableFrame;
            }
        }

        /// <inheritdoc cref="WorldAccessor.FixedDeltaTime"/>
        public float FixedDeltaTime
        {
            get
            {
                CheckFixedTimeAllowed();
                return _data->Time.FixedDeltaTime;
            }
        }

        /// <inheritdoc cref="WorldAccessor.FixedElapsedTime"/>
        public float FixedElapsedTime
        {
            get
            {
                CheckFixedTimeAllowed();
                return _data->Time.FixedElapsedTime;
            }
        }

        /// <inheritdoc cref="WorldAccessor.VariableDeltaTime"/>
        public float VariableDeltaTime
        {
            get
            {
                Native.AssertCanUseVariableData();
                return _data->Time.VariableDeltaTime;
            }
        }

        /// <inheritdoc cref="WorldAccessor.VariableElapsedTime"/>
        public float VariableElapsedTime
        {
            get
            {
                Native.AssertCanUseVariableData();
                return _data->Time.VariableElapsedTime;
            }
        }

        /// <inheritdoc cref="WorldAccessor.InterpolatedFixedElapsedTime"/>
        public float InterpolatedFixedElapsedTime
        {
            get
            {
                Native.AssertCanUseVariableData();
                return _data->Time.FixedElapsedTime + _data->Time.InterpolationOffset;
            }
        }

        internal float InterpolationOffset => _data->Time.InterpolationOffset;

        /// <inheritdoc cref="WorldAccessor.GlobalEntityIndex"/>
        public EntityIndex GlobalEntityIndex => new(0, _data->Facts.Global);

        /// <inheritdoc cref="WorldAccessor.GlobalEntityHandle"/>
        public EntityHandle GlobalEntityHandle => GlobalEntityIndex.ToHandle(ToNative());

        ref NativeWorldAccessor Native => ref _data->Worlds.ElementAt(Index);

        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        void CheckFixedTimeAllowed()
        {
            ref var time = ref _data->Time;
            if (!(time.IsExecutingSystems == 0 || !Native.IsFixed || time.PoisonFixedTime == 0))
                throw new InvalidOperationException(
                    "Cannot read wall time in the fixed-update phase when WorldSettings.AssertNoTimeInFixedPhase is enabled. Use FixedFrame as a tick counter instead."
                );
        }

        internal ref JobSchedulerData Data => ref *_data;

        public static implicit operator SystemWorld(WorldAccessor world) => world.ToSystemWorld();

        // ponytail: lets C# pass a SystemWorld where a WorldAccessor is taken, until the class is internal.
        public static implicit operator WorldAccessor(SystemWorld world) => world.Accessor;

        public NativeWorldAccessor ToNative() => _data->Worlds[Index];

        public SystemQuery Query() => new(this, default);

        /// <inheritdoc cref="WorldAccessor.GlobalComponent"/>
        public SystemComponent<T> GlobalComponent<T>()
            where T : unmanaged, IEntityComponent => new(this, GroupIndex.Null, 0);

        /// <inheritdoc cref="EntityIndex.Component{T}(WorldAccessor)"/>
        public SystemComponent<T> Component<T>(EntityIndex entity)
            where T : unmanaged, IEntityComponent => new(this, entity.GroupIndex, entity.Index);

        /// <inheritdoc cref="WorldAccessor.ComponentBuffer{T}"/>
        public SystemComponentBuffer<T> ComponentBuffer<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => new(this, group);

        /// <inheritdoc cref="EntityHandle.Component{T}(WorldAccessor)"/>
        public SystemComponent<T> Component<T>(EntityHandle entity)
            where T : unmanaged, IEntityComponent => Component<T>(entity.ToIndex(ToNative()));

        /// <inheritdoc cref="EntityIndex.TryComponent{T}(WorldAccessor, out ComponentAccessor{T})"/>
        public bool TryComponent<T>(EntityIndex entity, out SystemComponent<T> component)
            where T : unmanaged, IEntityComponent
        {
            component = Component<T>(entity);
            int column = _data->GetAccessColumn(
                Index,
                entity.GroupIndex,
                TypeId<T>.Value,
                isWrite: false
            );
            return column != ComponentTable.NoColumn && entity.Index < _data->Table[column].Count;
        }

        /// <inheritdoc cref="EntityHandle.TryComponent{T}(WorldAccessor, out ComponentAccessor{T})"/>
        public bool TryComponent<T>(EntityHandle entity, out SystemComponent<T> component)
            where T : unmanaged, IEntityComponent
        {
            if (!entity.TryToIndex(ToNative(), out var index))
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
        public SystemJobTracker TrackExternalJob(JobHandle handle)
        {
            var job = new PendingJob { Handle = handle };
            _data->Tracker.Track(job);
            return new SystemJobTracker(this, job);
        }

        /// <inheritdoc cref="WorldAccessor.CountEntitiesInGroup"/>
        public int CountEntitiesInGroup(GroupIndex group)
        {
            int column = _data->Table.FindFirst(group);
            return column == ComponentTable.NoColumn ? 0 : _data->Table[column].Count;
        }

        /// <inheritdoc cref="WorldAccessor.CountAllEntities"/>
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
        public NativeEntityInitializer AddEntity(TagSet tags)
        {
            ref var native = ref Native;
            int group = native.GroupOf(tags);
            CheckCanChangeStructure(GroupIndex.FromIndex(group));
            return native.AddEntityOnMainThread(group);
        }

        public NativeEntityInitializer AddEntity<T1>()
            where T1 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1>());

        public NativeEntityInitializer AddEntity<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2>());

        public NativeEntityInitializer AddEntity<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3>());

        public NativeEntityInitializer AddEntity<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3, T4>());

        // The rule of WorldAccessor.AssertCanMakeStructuralChangesToGroup.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        void CheckCanChangeStructure(GroupIndex group)
        {
            ref var native = ref Native;
            if (
                !(
                    _data->ExecutingAccessorId == 0
                    || native.AccessorId == _data->ExecutingAccessorId
                )
            )
                throw new InvalidOperationException(
                    $"Accessor {native.AccessorId} cannot be used during Fixed-role system execute. Only the currently-executing system's own accessor may touch ECS state."
                );
            if (native.CanMutateSimulation && native.CanUseVariableData)
            {
                return;
            }

            if (_data->Facts.IsVariableUpdateOnly(group))
            {
                if (native.IsFixed)
                    throw new InvalidOperationException(
                        "Cannot modify a [VariableUpdateOnly] template from a Fixed-role accessor. Structural changes (add/remove/move) on it must come from Variable-role, input-system or Unrestricted-role accessors."
                    );
                return;
            }

            if (!native.IsFixed)
                throw new InvalidOperationException(
                    "Structural changes on templates that are not [VariableUpdateOnly] require a Fixed-role or Unrestricted-role accessor."
                );
        }

        /// <inheritdoc cref="WorldAccessor.CountEntitiesWithTags(TagSet)"/>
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

        /// <inheritdoc cref="WorldAccessor.Rng"/>
        public ref Rng Rng
        {
            get
            {
                var world = ToNative();
                CheckHasPhase(world);
                if (world.CanMutateSimulation)
                {
                    return ref _data->FixedRng;
                }

                return ref _data->VariableRng;
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckHasPhase(in NativeWorldAccessor world)
        {
            if (world.CanMutateSimulation == world.CanUseVariableData)
                throw new InvalidOperationException(
                    "An Unrestricted-role accessor has no phase: use FixedRng or VariableRng"
                );
        }

        /// <inheritdoc cref="WorldAccessor.FixedRng"/>
        public ref Rng FixedRng
        {
            get
            {
                ToNative().AssertStructuralChangesAllowed();
                return ref _data->FixedRng;
            }
        }

        /// <inheritdoc cref="WorldAccessor.VariableRng"/>
        public ref Rng VariableRng
        {
            get
            {
                ToNative().AssertCanUseVariableData();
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

        void RemoveEntities(in SystemQuery query)
        {
            var world = ToNative();
            foreach (var entity in query.Indices())
            {
                world.RemoveEntity(entity);
            }
        }

        /// <inheritdoc cref="WorldAccessor.Set{T}"/>
        public SetAccessor<T> Set<T>()
            where T : struct, IEntitySet => new(this);

        /// <inheritdoc cref="WorldAccessor.Set(SetId)"/>
        public SetByIdAccessor Set(SetId setId) => new(this, setId);

        /// <inheritdoc cref="WorldAccessor.SetSystemPaused"/>
        public void SetSystemPaused(int systemIndex, bool paused)
        {
            ToNative().AssertStructuralChangesAllowed();
            _data->EnableBits.SetPaused(systemIndex, paused);
        }

        /// <inheritdoc cref="WorldAccessor.IsSystemPaused"/>
        public bool IsSystemPaused(int systemIndex) => _data->EnableBits.IsPaused(systemIndex);

        /// <inheritdoc cref="WorldAccessor.SetSystemEnabled"/>
        public void SetSystemEnabled(int systemIndex, EnableChannel channel, bool enabled)
        {
            ToNative().AssertCanUseVariableData();
            _data->EnableBits.SetEnabled(systemIndex, channel, enabled);
        }

        /// <inheritdoc cref="WorldAccessor.IsSystemEnabled"/>
        public bool IsSystemEnabled(int systemIndex, EnableChannel channel) =>
            _data->EnableBits.IsEnabled(systemIndex, channel);

        /// <inheritdoc cref="WorldAccessor.IsSystemEffectivelyEnabled"/>
        public bool IsSystemEffectivelyEnabled(int systemIndex) =>
            _data->EnableBits.IsEffectivelyEnabled(systemIndex);

        // Waits for the jobs that write the set, then takes in what they added and removed.
        internal EntitySetStorage SyncSetForRead(SetId id) => SyncSet(id, isWrite: false);

        // Also waits for the jobs that read the set.
        internal EntitySetStorage SyncSetForWrite(SetId id)
        {
            ToNative().AssertStructuralChangesAllowed();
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
            in SystemQuery query,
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
    /// What <see cref="SystemWorld.TrackExternalJob"/> returns: declares the components of the
    /// job, as <see cref="ExternalJobTracker"/> does.
    /// </summary>
    public readonly struct SystemJobTracker
    {
        readonly SystemWorld _world;
        readonly PendingJob _job;

        internal SystemJobTracker(SystemWorld world, PendingJob job)
        {
            _world = world;
            _job = job;
        }

        public SystemJobTracker ReadsGlobal<T>()
            where T : unmanaged, IEntityComponent => Group<T>(GroupIndex.Null, isWrite: false);

        public SystemJobTracker WritesGlobal<T>()
            where T : unmanaged, IEntityComponent => Group<T>(GroupIndex.Null, isWrite: true);

        public SystemJobTracker Reads<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Group<T>(group, isWrite: false);

        public SystemJobTracker Writes<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Group<T>(group, isWrite: true);

        /// <summary>Groups of the tags that lack the component are skipped.</summary>
        public SystemJobTracker Reads<T>(TagSet tags)
            where T : unmanaged, IEntityComponent
        {
            _world.TrackComponent<T>(_job, tags, isWrite: false);
            return this;
        }

        /// <inheritdoc cref="Reads{T}(TagSet)"/>
        public SystemJobTracker Writes<T>(TagSet tags)
            where T : unmanaged, IEntityComponent
        {
            _world.TrackComponent<T>(_job, tags, isWrite: true);
            return this;
        }

        SystemJobTracker Group<T>(GroupIndex group, bool isWrite)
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
    public readonly struct SystemComponent<T>
        where T : unmanaged, IEntityComponent
    {
        readonly SystemWorld _world;

        // Null: the global entity's group.
        readonly GroupIndex _group;
        readonly int _index;

        internal SystemComponent(SystemWorld world, GroupIndex group, int index)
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
        static void CheckEntityIndex(int index, int count)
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
    public readonly struct SystemComponentBuffer<T>
        where T : unmanaged, IEntityComponent
    {
        readonly SystemWorld _world;
        readonly GroupIndex _group;

        internal SystemComponentBuffer(SystemWorld world, GroupIndex group)
        {
            _world = world;
            _group = group;
        }

        public GroupIndex GroupIndex => _group;

        public NativeComponentBufferRead<T> Read
        {
            get
            {
                int column = FindColumn(isWrite: false);
                ref var data = ref _world.Data;
                data.CompleteForAccess(_world.Index, column, isWrite: false);
                ref var values = ref data.Table[column];
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new NativeComponentBufferRead<T>(
                    values.Values.Reinterpret<T>(),
                    values.Safety
                );
#else
                return new NativeComponentBufferRead<T>(values.Values.Reinterpret<T>());
#endif
            }
        }

        public NativeComponentBufferWrite<T> Write
        {
            get
            {
                int column = FindColumn(isWrite: true);
                ref var data = ref _world.Data;
                data.CompleteForAccess(_world.Index, column, isWrite: true);
                ref var values = ref data.Table[column];
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                return new NativeComponentBufferWrite<T>(
                    values.Values.Reinterpret<T>(),
                    values.Safety
                );
#else
                return new NativeComponentBufferWrite<T>(values.Values.Reinterpret<T>());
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
