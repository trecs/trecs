using System.ComponentModel;
using System.Runtime.CompilerServices;
using Trecs.Collections;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs.Internal
{
    /// <summary>
    /// Opaque, read-only view of an array of dense entity indices used by the sparse
    /// iteration shim that <see cref="JobGenerator"/> emits. Wraps a
    /// <see cref="NativeArray{T}"/> internally so source-generated job code can declare
    /// a <c>[FromWorld]</c> equivalent field of this type without needing the user
    /// assembly to reference <c>Unity.Collections</c> directly.
    /// <para>
    /// User code should never construct or read this — only the source-generator
    /// emission for sparse <c>(SparseQueryBuilder)</c> schedule overloads does.
    /// </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct JobSparseIndices
    {
        // Fully qualified to disambiguate from System.ComponentModel.ReadOnlyAttribute
        // (the using-directive at the top of this file pulls that one in alongside
        // Unity.Collections, leading to CS0104 if we just write [ReadOnly]).
        [Unity.Collections.ReadOnly]
        internal NativeArray<int> _array;

        public int Length
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _array.Length;
        }

        public int this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _array[i];
        }
    }

    /// <summary>
    /// Owns the backing storage for a <see cref="JobSparseIndices"/>. The pre-walk
    /// helper allocates a TempJob <see cref="NativeList{T}"/> and hands its
    /// <see cref="NativeList{T}.AsArray"/> view to the shim's
    /// <see cref="JobSparseIndices"/> field; this lifetime token must be disposed
    /// (chained off the scheduled job's <see cref="JobHandle"/>) so the underlying
    /// memory is released after the job completes.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct JobSparseIndicesLifetime
    {
        internal NativeList<int> _list;

        public JobHandle Dispose(JobHandle handle) => _list.Dispose(handle);

        public void Dispose() => _list.Dispose();
    }

    /// <summary>
    /// Public extension methods that are intended for use exclusively by source-generated
    /// job code (<see cref="JobGenerator"/>'s emission). They thinly wrap internal Trecs
    /// scheduling APIs so that generated job code can run in user assemblies without
    /// requiring <c>[InternalsVisibleTo]</c> friend access.
    /// <para>
    /// User code should never call these directly — use the generated
    /// <c>ScheduleParallel(World)</c> / <c>ScheduleParallel(World.Query()…)</c>
    /// member methods on a job struct instead.
    /// </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class JobGenSchedulingExtensions
    {
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static RuntimeJobScheduler GetJobSchedulerForJob(this WorldAccessor world) =>
            world.JobScheduler;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static (ComponentBufferRead<T> buffer, int count) GetBufferReadForJob<T>(
            this WorldAccessor world,
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent => world.GetBufferReadForJobScheduling<T>(group);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static (ComponentBufferWrite<T> buffer, int count) GetBufferWriteForJob<T>(
            this WorldAccessor world,
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent => world.GetBufferWriteForJobScheduling<T>(group);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityHandleBuffer GetEntityHandleBufferForJob(
            this WorldAccessor world,
            GroupIndex group
        ) => world.GetEntityHandleBufferForJobScheduling(group);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentRead<T> GetNativeComponentReadForJob<T>(
            this WorldAccessor world,
            EntityIndex entityIndex
        )
            where T : unmanaged, IEntityComponent =>
            world.GetComponentReadForJobScheduling<T>(entityIndex);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentWrite<T> GetNativeComponentWriteForJob<T>(
            this WorldAccessor world,
            EntityIndex entityIndex
        )
            where T : unmanaged, IEntityComponent =>
            world.GetComponentWriteForJobScheduling<T>(entityIndex);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static int GetLookupForJob<T>(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups
        )
            where T : unmanaged, IEntityComponent => world.JobScheduler.GetLookup<T>(groups);

        /// <param name="lookup">As of <see cref="GetLookupForJob"/>.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentLookupRead<T> CreateNativeComponentLookupReadForJob<T>(
            this WorldAccessor world,
            int lookup
        )
            where T : unmanaged, IEntityComponent
        {
            world.CheckLookupAccess(lookup, isWrite: false);
            return new(
                world.JobScheduler.Data.GetLookup(lookup)
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                ,
                world.JobScheduler.Tracker.AcquireLookupSafety(),
                ComponentLookupRead<T>.StaticSafetyId
#endif
            );
        }

        /// <param name="lookup">As of <see cref="GetLookupForJob"/>.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentLookupWrite<T> CreateNativeComponentLookupWriteForJob<T>(
            this WorldAccessor world,
            int lookup
        )
            where T : unmanaged, IEntityComponent
        {
            world.CheckLookupAccess(lookup, isWrite: true);
            return new(
                world.JobScheduler.Data.GetLookup(lookup)
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                ,
                world.JobScheduler.Tracker.AcquireLookupSafety(),
                ComponentLookupWrite<T>.StaticSafetyId
#endif
            );
        }

        // ── NativeFactory helpers (buffer extraction from lookups) ──

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentBufferRead<T> GetBufferForGroupForJob<T>(
            this ComponentLookupRead<T> lookup,
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent => lookup.GetBufferForGroupInternal(group);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentBufferWrite<T> GetBufferForGroupForJob<T>(
            this ComponentLookupWrite<T> lookup,
            GroupIndex group
        )
            where T : unmanaged, IEntityComponent => lookup.GetBufferForGroupInternal(group);

        // ── SetCommandBuffer (job-side set writes, flushed by SetFlushJob) ──

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SetCommandBuffer<TSet> CreateNativeSetCommandBufferForJob<TSet>(
            this WorldAccessor world
        )
            where TSet : struct, IEntitySet
        {
            world.AssertCanMakeStructuralChanges();
            return world.GetSetForJobScheduling<TSet>().CreateWriter<TSet>();
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobHandle IncludeNativeSetCommandBufferDepsForJob<TSet>(
            this WorldAccessor world,
            JobHandle deps
        )
            where TSet : struct, IEntitySet
        {
            var rid = ResourceId.Set(EntitySet<TSet>.Value.Id);
            var scheduler = world.JobScheduler;
            var collection = world.GetSetForJobScheduling<TSet>();
            for (int i = 0; i < collection._registeredGroups.Length; i++)
                deps = scheduler.IncludeWriteDep(deps, rid, collection._registeredGroups[i]);
            return deps;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static unsafe void TrackNativeSetCommandBufferDepsForJob<TSet>(
            this WorldAccessor world,
            JobHandle handle
        )
            where TSet : struct, IEntitySet
        {
            var rid = ResourceId.Set(EntitySet<TSet>.Value.Id);
            var scheduler = world.JobScheduler;
            var collection = world.GetSetForJobScheduling<TSet>();

            var flushJob = new SetFlushJob
            {
                AddQueue = collection._jobAddQueue,
                RemoveQueue = collection._jobRemoveQueue,
                EntriesPerGroup = collection._entriesPerGroup,
                RegisteredGroups = collection._registeredGroups,
                ClearRequested = collection._jobClearRequested,
            };
            var flushHandle = flushJob.Schedule(handle);

            var name = SetFlushJobName<TSet>.Value;
            for (int i = 0; i < collection._registeredGroups.Length; i++)
                scheduler.TrackJobWrite(flushHandle, rid, collection._registeredGroups[i], name);
        }

        static class SetFlushJobName<TSet>
        {
            public static readonly string Value = "SetFlushJob<" + typeof(TSet).Name + ">";
        }

        // ── JobSetIndices (read-only set indices for one group) ──

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobSetIndices<TSet> GetSetIndicesForJob<TSet>(
            this WorldAccessor world,
            GroupIndex group
        )
            where TSet : struct, IEntitySet
        {
            var collection = world.GetSetForJobScheduling<TSet>();
            if (collection.TryGetGroupEntry(group, out var groupEntry))
            {
                var indices = groupEntry.Indices;
                return new JobSetIndices<TSet>(indices.Buffer, indices.Count);
            }
            return default;
        }

        // ── JobSetRead (read + deferred set ops) ──

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobSetRead<TSet> CreateNativeSetReadForJob<TSet>(this WorldAccessor world)
            where TSet : struct, IEntitySet
        {
            var collection = world.GetSetForJobScheduling<TSet>();
            return new JobSetRead<TSet>(collection);
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobHandle IncludeNativeSetReadDepsForJob<TSet>(
            this WorldAccessor world,
            JobHandle deps
        )
            where TSet : struct, IEntitySet
        {
            var setId = EntitySet<TSet>.Value.Id;
            var rid = ResourceId.Set(setId);
            var scheduler = world.JobScheduler;
            var collection = world.GetSetForJobScheduling(setId);
            for (int i = 0; i < collection._registeredGroups.Length; i++)
                deps = scheduler.IncludeReadDep(deps, rid, collection._registeredGroups[i]);
            return deps;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void TrackNativeSetReadDepsForJob<TSet>(
            this WorldAccessor world,
            JobHandle handle
        )
            where TSet : struct, IEntitySet
        {
            var setId = EntitySet<TSet>.Value.Id;
            var rid = ResourceId.Set(setId);
            var scheduler = world.JobScheduler;
            var collection = world.GetSetForJobScheduling(setId);
            var name = SetReadName<TSet>.Value;
            for (int i = 0; i < collection._registeredGroups.Length; i++)
                scheduler.TrackJobRead(handle, rid, collection._registeredGroups[i], name);
        }

        static class SetReadName<TSet>
        {
            public static readonly string Value = "SetRead<" + typeof(TSet).Name + ">";
        }

        // ── Sparse iteration helpers ──

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static (
            JobSparseIndices indices,
            JobSparseIndicesLifetime lifetime,
            int count
        ) AllocateSparseIndicesForJob(this WorldAccessor world, SparseGroupSlice slice)
        {
            var list = new NativeList<int>(64, Allocator.TempJob);
            foreach (var idx in slice.Indices)
                list.Add(idx);
            var indices = new JobSparseIndices { _array = list.AsArray() };
            var lifetime = new JobSparseIndicesLifetime { _list = list };
            return (indices, lifetime, list.Length);
        }
    }
}
