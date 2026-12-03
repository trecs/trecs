using System.Collections.Generic;
using System.ComponentModel;
using Trecs.Collections;
using Unity.Collections;
using Unity.Jobs;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    /// <summary>A plan, for source-generated scheduling code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct JobPlanHandle
    {
        readonly JobPlan _plan;
        readonly string _name;

        internal JobPlanHandle(in JobPlan plan, string name)
        {
            _plan = plan;
            _name = name;
        }

        public bool IsCreated => _name != null;

        internal int World => _plan.World;

        /// <summary>One job for each group that holds entities.</summary>
        /// <param name="job">Its planned fields get filled.</param>
        public JobHandle ScheduleGroups<TJob>(
            WorldAccessor world,
            ref TJob job,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct
        {
            world.PrepareSchedule(this);
            var error = JobPlanScheduler.ScheduleGroups(
                ref world.JobScheduler.Data,
                _plan,
                JobData.Of(ref job),
                batchSize,
                ref dependency
            );
            ThrowIfFailed(error);
            return dependency;
        }

        public JobHandle Schedule<TJob>(WorldAccessor world, ref TJob job, JobHandle dependency)
            where TJob : struct => ScheduleOne(world, ref job, JobCount.Once, dependency);

        /// <param name="batchSize">0: chosen by the count.</param>
        public JobHandle ScheduleParallel<TJob>(
            WorldAccessor world,
            ref TJob job,
            int count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct =>
            ScheduleOne(world, ref job, JobCount.Of(count, batchSize), dependency);

        public JobHandle ScheduleParallel<TJob, TCount>(
            WorldAccessor world,
            ref TJob job,
            NativeList<TCount> count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct
            where TCount : unmanaged =>
            ScheduleOne(world, ref job, JobCount.Of(count, batchSize), dependency);

        public unsafe JobHandle ScheduleParallel<TJob>(
            WorldAccessor world,
            ref TJob job,
            int* count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct =>
            ScheduleOne(world, ref job, JobCount.Of(count, batchSize), dependency);

        /// <param name="group">Into the groups of the plan.</param>
        internal void FillCallback(WorldAccessor world, in JobData callback, int group)
        {
            world.PrepareCallback(this);
            var error = JobPlanScheduler.FillCallback(
                ref world.JobScheduler.Data,
                _plan,
                callback,
                group
            );
            ThrowIfFailed(error);
        }

        JobHandle ScheduleOne<TJob>(
            WorldAccessor world,
            ref TJob job,
            JobCount count,
            JobHandle dependency
        )
            where TJob : struct
        {
            world.PrepareSchedule(this);
            var error = JobPlanScheduler.ScheduleOne(
                ref world.JobScheduler.Data,
                _plan,
                JobData.Of(ref job),
                count,
                ref dependency
            );
            ThrowIfFailed(error);
            return dependency;
        }

        void ThrowIfFailed(JobPlanError error)
        {
            TrecsAssert.That(
                error != JobPlanError.MissingComponent,
                "Job {0}: a group that its query matches lacks a component that it iterates. Add .WithComponents<T>() to the query, narrow it via tags, or set MatchByComponents = true on the iteration attribute.",
                _name
            );
            TrecsAssert.That(
                error != JobPlanError.NotSingle,
                "Job {0}: a [FromSingleEntity] or [FromGlobalEntity] field matches no entity, or more than one",
                _name
            );
        }
    }

    /// <summary>The plans of one accessor.</summary>
    internal sealed class JobPlanCache
    {
        // By JobTypeIndex. The plan for the query of the job's own attributes.
        JobPlanHandle[] _plans = System.Array.Empty<JobPlanHandle>();

        // By JobTypeIndex. Plans for other queries and tags.
        List<Variant>[] _variants = System.Array.Empty<List<Variant>>();

        // Into the worlds of the scheduler.
        int _nativeWorld = -1;

        public JobPlanHandle Get(int jobType) =>
            jobType < _plans.Length ? _plans[jobType] : default;

        public void Set(int jobType, JobPlanHandle plan)
        {
            GrowTo(ref _plans, jobType);
            _plans[jobType] = plan;
        }

        public JobPlanHandle Get(
            int jobType,
            object groupsIdentity,
            System.ReadOnlySpan<TagSet> tags
        )
        {
            if (jobType >= _variants.Length || _variants[jobType] == null)
            {
                return default;
            }

            foreach (var variant in _variants[jobType])
            {
                if (
                    variant.GroupsIdentity == groupsIdentity
                    && System.MemoryExtensions.SequenceEqual(tags, variant.Tags)
                )
                {
                    return variant.Plan;
                }
            }

            return default;
        }

        public void Set(
            int jobType,
            object groupsIdentity,
            System.ReadOnlySpan<TagSet> tags,
            JobPlanHandle plan
        )
        {
            GrowTo(ref _variants, jobType);
            (_variants[jobType] ??= new()).Add(new Variant(groupsIdentity, tags.ToArray(), plan));
        }

        public int GetNativeWorld(WorldAccessor world)
        {
            if (_nativeWorld < 0)
            {
                ref var data = ref world.JobScheduler.Data;
                _nativeWorld = data.Worlds.Length;
                data.Worlds.Add(world.ToNative());
            }

            return _nativeWorld;
        }

        static void GrowTo<T>(ref T[] array, int index)
        {
            if (index >= array.Length)
            {
                System.Array.Resize(ref array, index + 1);
            }
        }

        readonly struct Variant
        {
            public readonly object GroupsIdentity;
            public readonly TagSet[] Tags;
            public readonly JobPlanHandle Plan;

            public Variant(object groupsIdentity, TagSet[] tags, JobPlanHandle plan)
            {
                GroupsIdentity = groupsIdentity;
                Tags = tags;
                Plan = plan;
            }
        }
    }

    [NoAutoStaticsCleanup]
    internal static class JobTypeIndex
    {
        static int _count;

        internal static int Next() => System.Threading.Interlocked.Increment(ref _count) - 1;
    }

    internal static class JobTypeIndex<TJob>
    {
        internal static readonly int Value = JobTypeIndex.Next();
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class JobPlanExtensions
    {
        /// <summary>The plan for the query of the job's own attributes. Not created yet: default.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobPlanHandle GetJobPlan<TJob>(this WorldAccessor world) =>
            world.JobPlans.Get(JobTypeIndex<TJob>.Value);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SetJobPlan<TJob>(this WorldAccessor world, JobPlanHandle plan) =>
            world.JobPlans.Set(JobTypeIndex<TJob>.Value, plan);

        /// <summary>The plan for other groups, or for tags passed to the schedule call.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static JobPlanHandle GetJobPlan<TJob>(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups,
            System.ReadOnlySpan<TagSet> tags
        ) => world.JobPlans.Get(JobTypeIndex<TJob>.Value, groups.Identity, tags);

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SetJobPlan<TJob>(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups,
            System.ReadOnlySpan<TagSet> tags,
            JobPlanHandle plan
        ) => world.JobPlans.Set(JobTypeIndex<TJob>.Value, groups.Identity, tags, plan);
    }
}
