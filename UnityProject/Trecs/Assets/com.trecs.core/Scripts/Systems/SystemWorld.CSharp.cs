using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs
{
    // Members that only C# on the main thread runs: they reach the WorldAccessor through the world
    // index, so Burst refuses them at compile time.
    public readonly partial struct SystemWorld
    {
        /// <inheritdoc cref="WorldAccessor.Role"/>
        public AccessorRole Role => Accessor.Role;

        /// <inheritdoc cref="WorldAccessor.IsExecutingSystems"/>
        public bool IsExecutingSystems => Accessor.IsExecutingSystems;

        /// <inheritdoc cref="WorldAccessor.IsPaused"/>
        public bool IsPaused
        {
            get => Accessor.IsPaused;
            set => Accessor.IsPaused = value;
        }

        /// <inheritdoc cref="WorldAccessor.FixedIsPaused"/>
        public bool FixedIsPaused
        {
            get => Accessor.FixedIsPaused;
            set => Accessor.FixedIsPaused = value;
        }

        /// <inheritdoc cref="WorldAccessor.StepFixedFrame"/>
        public void StepFixedFrame() => Accessor.StepFixedFrame();

        /// <inheritdoc cref="WorldAccessor.Rng"/>
        public Rng Rng => Accessor.Rng;

        /// <inheritdoc cref="WorldAccessor.FixedRng"/>
        public Rng FixedRng => Accessor.FixedRng;

        /// <inheritdoc cref="WorldAccessor.VariableRng"/>
        public Rng VariableRng => Accessor.VariableRng;

        /// <inheritdoc cref="WorldAccessor.DebugName"/>
        public string DebugName => Accessor.DebugName;

        /// <inheritdoc cref="WorldAccessor.CreatedAtFile"/>
        public string CreatedAtFile => Accessor.CreatedAtFile;

        /// <inheritdoc cref="WorldAccessor.CreatedAtLine"/>
        public int CreatedAtLine => Accessor.CreatedAtLine;

        /// <inheritdoc cref="WorldAccessor.Id"/>
        public int Id => Accessor.Id;

        /// <inheritdoc cref="WorldAccessor.WorldInfo"/>
        public WorldInfo WorldInfo => Accessor.WorldInfo;

        /// <inheritdoc cref="WorldAccessor.HasOutstandingJobs"/>
        public bool HasOutstandingJobs => Accessor.HasOutstandingJobs;

        /// <inheritdoc cref="WorldAccessor.GlobalEntityHandle"/>
        public EntityHandle GlobalEntityHandle => Accessor.GlobalEntityHandle;

        /// <inheritdoc cref="WorldAccessor.GlobalEntityIndex"/>
        public EntityIndex GlobalEntityIndex => Accessor.GlobalEntityIndex;

        /// <inheritdoc cref="WorldAccessor.VariableElapsedTime"/>
        public float VariableElapsedTime => Accessor.VariableElapsedTime;

        /// <inheritdoc cref="WorldAccessor.FixedDeltaTime"/>
        public float FixedDeltaTime => Accessor.FixedDeltaTime;

        /// <inheritdoc cref="WorldAccessor.VariableDeltaTime"/>
        public float VariableDeltaTime => Accessor.VariableDeltaTime;

        /// <inheritdoc cref="WorldAccessor.FixedElapsedTime"/>
        public float FixedElapsedTime => Accessor.FixedElapsedTime;

        /// <inheritdoc cref="WorldAccessor.InterpolatedFixedElapsedTime"/>
        public float InterpolatedFixedElapsedTime => Accessor.InterpolatedFixedElapsedTime;

        /// <inheritdoc cref="WorldAccessor.VariableFrame"/>
        public int VariableFrame => Accessor.VariableFrame;

        /// <inheritdoc cref="WorldAccessor.Events"/>
        public EntityEventsBuilder Events => Accessor.Events;

        /// <inheritdoc cref="WorldAccessor.TrackExternalJob"/>
        public ExternalJobTracker TrackExternalJob(JobHandle handle, string name) =>
            Accessor.TrackExternalJob(handle, name);

        /// <inheritdoc cref="WorldAccessor.KickJobs"/>
        public void KickJobs() => Accessor.KickJobs();

        /// <inheritdoc cref="WorldAccessor.SyncMainThread"/>
        public bool SyncMainThread<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Accessor.SyncMainThread<T>(group);

        /// <inheritdoc cref="WorldAccessor.Submit"/>
        public void Submit() => Accessor.Submit();

        /// <inheritdoc cref="WorldAccessor.RemoveEntitiesWithTags(TagSet)"/>
        public void RemoveEntitiesWithTags(TagSet tags) => Accessor.RemoveEntitiesWithTags(tags);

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

        /// <inheritdoc cref="WorldAccessor.CountEntitiesInGroups"/>
        public int CountEntitiesInGroups(ReadOnlyList<GroupIndex> groups) =>
            Accessor.CountEntitiesInGroups(groups);

        /// <inheritdoc cref="WorldAccessor.CountEntitiesInGroup"/>
        public int CountEntitiesInGroup(GroupIndex group) => Accessor.CountEntitiesInGroup(group);

        /// <inheritdoc cref="WorldAccessor.CountAllEntities"/>
        public int CountAllEntities() => Accessor.CountAllEntities();

        /// <inheritdoc cref="WorldAccessor.AddEntity(TagSet, string, int)"/>
        public EntityInitializer AddEntity(
            TagSet tags,
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        ) => Accessor.AddEntity(tags, callerFile, callerLine);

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

        /// <inheritdoc cref="WorldAccessor.Warmup(GroupIndex, int)"/>
        public void Warmup(GroupIndex group, int initialCapacity = 1) =>
            Accessor.Warmup(group, initialCapacity);

        /// <inheritdoc cref="WorldAccessor.Warmup(TagSet, int)"/>
        public void Warmup(TagSet tags, int initialCapacity = 1) =>
            Accessor.Warmup(tags, initialCapacity);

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

        /// <inheritdoc cref="WorldAccessor.WarmupAllGroups"/>
        public void WarmupAllGroups(int initialCapacityPerGroup = 1) =>
            Accessor.WarmupAllGroups(initialCapacityPerGroup);

        /// <inheritdoc cref="WorldAccessor.ComponentBuffer"/>
        public ComponentBufferAccessor<T> ComponentBuffer<T>(GroupIndex group)
            where T : unmanaged, IEntityComponent => Accessor.ComponentBuffer<T>(group);

        /// <inheritdoc cref="WorldAccessor.ReserveEntityHandles"/>
        public NativeArray<EntityHandle> ReserveEntityHandles(int count, Allocator allocator) =>
            Accessor.ReserveEntityHandles(count, allocator);

        /// <inheritdoc cref="WorldAccessor.Set{T}"/>
        public SetAccessor<T> Set<T>()
            where T : struct, IEntitySet => Accessor.Set<T>();

        /// <inheritdoc cref="WorldAccessor.Set(SetId)"/>
        public SetByIdAccessor Set(SetId setId) => Accessor.Set(setId);

        /// <inheritdoc cref="WorldAccessor.GetSystems"/>
        public IReadOnlyList<SystemEntry> GetSystems() => Accessor.GetSystems();

        /// <inheritdoc cref="WorldAccessor.SetSystemPaused"/>
        public void SetSystemPaused(int systemIndex, bool paused) =>
            Accessor.SetSystemPaused(systemIndex, paused);

        /// <inheritdoc cref="WorldAccessor.IsSystemPaused"/>
        public bool IsSystemPaused(int systemIndex) => Accessor.IsSystemPaused(systemIndex);

        /// <inheritdoc cref="WorldAccessor.SetSystemEnabled"/>
        public void SetSystemEnabled(int systemIndex, EnableChannel channel, bool enabled) =>
            Accessor.SetSystemEnabled(systemIndex, channel, enabled);

        /// <inheritdoc cref="WorldAccessor.IsSystemEnabled"/>
        public bool IsSystemEnabled(int systemIndex, EnableChannel channel) =>
            Accessor.IsSystemEnabled(systemIndex, channel);

        /// <inheritdoc cref="WorldAccessor.IsSystemEffectivelyEnabled"/>
        public bool IsSystemEffectivelyEnabled(int systemIndex) =>
            Accessor.IsSystemEffectivelyEnabled(systemIndex);

        /// <inheritdoc cref="WorldAccessor.BlobCache"/>
        public BlobCache BlobCache => Accessor.BlobCache;

        /// <summary>For source-generated code: registers an entity callback that runs in C#.</summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public EntityCallbackSubscription RegisterCallback(
            in SystemQuery query,
            int priority,
            EntityCallbackEvents events,
            EntitiesAddedObserver observer
        ) =>
            Accessor.EventsManager.AddObserver(
                ((QueryBuilder)query).Groups(),
                events,
                priority,
                observer,
                DebugName,
                warnsAtDispose: false
            );
    }
}
