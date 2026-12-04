using System.ComponentModel;
using Unity.Collections;
using Unity.Jobs;

namespace Trecs.Internal
{
    /// <summary>One schedule of a job that has a plan. For source-generated code, in Burst too.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct JobScheduleRequest
    {
        readonly SystemWorld _world;

        // Null where the job's own tags apply.
        internal FixedList64Bytes<TagSet> Tags;

        internal QueryTerms Query;
        internal int JobType;
        internal int BatchSize;
        internal JobCount Count;
        byte _hasQuery;
        byte _isRun;

        /// <param name="tags">What the schedule call passes tags for, null where it does not.</param>
        public JobScheduleRequest(SystemWorld world, FixedList64Bytes<TagSet> tags)
        {
            this = default;
            _world = world;
            Tags = tags;
        }

        public JobScheduleRequest(SystemQuery query, FixedList64Bytes<TagSet> tags)
            : this(query.World, tags)
        {
            Query = query.Terms;
            _hasQuery = 1;
        }

        internal readonly int World => _world.Index;

        /// <summary>No: the query of the job's own attributes.</summary>
        internal readonly bool HasQuery => _hasQuery != 0;

        internal readonly bool IsRun => _isRun != 0;

        /// <summary>One job for each group that holds entities.</summary>
        /// <param name="job">Its planned fields get filled.</param>
        /// <param name="batchSize">0: chosen by the count.</param>
        public JobHandle ScheduleGroups<TJob>(ref TJob job, int batchSize, JobHandle dependency)
            where TJob : struct, IWorldJobFor
        {
            BatchSize = batchSize;
            SetJobFor<TJob>();
            return ScheduleGroups(JobData.Of(ref job), dependency);
        }

        public JobHandle Schedule<TJob>(ref TJob job, JobHandle dependency)
            where TJob : struct, IWorldJob
        {
            SetJob<TJob>();
            return ScheduleOne(JobData.Of(ref job), dependency);
        }

        /// <inheritdoc cref="ScheduleGroups"/>
        public JobHandle ScheduleParallel<TJob>(
            ref TJob job,
            int count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct, IWorldJobFor =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        public JobHandle ScheduleParallel<TJob, TCount>(
            ref TJob job,
            NativeList<TCount> count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct, IWorldJobFor
            where TCount : unmanaged =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        public unsafe JobHandle ScheduleParallel<TJob>(
            ref TJob job,
            int* count,
            int batchSize,
            JobHandle dependency
        )
            where TJob : struct, IWorldJobFor =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        public void RunGroups<TJob>(ref TJob job)
            where TJob : struct, IWorldJobFor
        {
            _isRun = 1;
            SetJobFor<TJob>();
            ScheduleGroups(JobData.Of(ref job), default);
        }

        public void Run<TJob>(ref TJob job)
            where TJob : struct, IWorldJob
        {
            _isRun = 1;
            SetJob<TJob>();
            ScheduleOne(JobData.Of(ref job), default);
        }

        public void Run<TJob>(ref TJob job, int count)
            where TJob : struct, IWorldJobFor
        {
            _isRun = 1;
            ScheduleParallel(ref job, JobCount.Of(count, count), default);
        }

        JobHandle ScheduleParallel<TJob>(ref TJob job, JobCount count, JobHandle dependency)
            where TJob : struct, IWorldJobFor
        {
            Count = count;
            SetJobFor<TJob>();
            return ScheduleOne(JobData.Of(ref job), dependency);
        }

        void SetJob<TJob>()
            where TJob : struct, IWorldJob
        {
            WorldJobs.EarlyJobInit<TJob>();
            JobType = JobType<TJob>.Index;
        }

        void SetJobFor<TJob>()
            where TJob : struct, IWorldJobFor
        {
            WorldForJobs.EarlyJobInit<TJob>();
            JobType = JobType<TJob>.Index;
        }

        readonly JobHandle ScheduleGroups(in JobData job, JobHandle dependency)
        {
            JobPlanScheduler.ScheduleGroups(ref _world.Data, this, job, ref dependency);
            _world.ThrowIfFailed();
            return dependency;
        }

        readonly JobHandle ScheduleOne(in JobData job, JobHandle dependency)
        {
            JobPlanScheduler.ScheduleOne(ref _world.Data, this, job, ref dependency);
            _world.ThrowIfFailed();
            return dependency;
        }
    }
}
