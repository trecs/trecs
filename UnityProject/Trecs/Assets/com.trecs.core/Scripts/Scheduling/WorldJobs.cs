using System;
using System.ComponentModel;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;

namespace Trecs.Internal
{
    /// <summary>
    /// Source generation adds this to a job whose Execute takes no index. Unity's IJob does the same,
    /// but Burst code cannot reach what Unity schedules it by.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [JobProducerType(typeof(WorldJobProducer<>))]
    public interface IWorldJob
    {
        void Execute();
    }

    /// <summary>Like <see cref="IWorldJob"/>, for a job whose Execute takes an index.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [JobProducerType(typeof(WorldJobForProducer<>))]
    public interface IWorldJobFor
    {
        void Execute(int index);
    }

    internal delegate void ExecuteWorldJob<T>(
        ref T job,
        IntPtr additionalData,
        IntPtr bufferRangePatchData,
        ref JobRanges ranges,
        int jobIndex
    );

    internal struct WorldJobProducer<T>
        where T : struct, IWorldJob
    {
        static IntPtr s_reflectionData;

        public static IntPtr GetReflectionData()
        {
            if (s_reflectionData == IntPtr.Zero)
            {
                s_reflectionData = JobsUtility.CreateJobReflectionData(
                    typeof(T),
                    (ExecuteWorldJob<T>)Execute
                );
            }

            return s_reflectionData;
        }

        public static void Execute(
            ref T job,
            IntPtr additionalData,
            IntPtr bufferRangePatchData,
            ref JobRanges ranges,
            int jobIndex
        ) => job.Execute();
    }

    internal struct WorldJobForProducer<T>
        where T : struct, IWorldJobFor
    {
        static IntPtr s_reflectionData;

        public static IntPtr GetReflectionData()
        {
            if (s_reflectionData == IntPtr.Zero)
            {
                s_reflectionData = JobsUtility.CreateJobReflectionData(
                    typeof(T),
                    (ExecuteWorldJob<T>)Execute
                );
            }

            return s_reflectionData;
        }

        public static unsafe void Execute(
            ref T job,
            IntPtr additionalData,
            IntPtr bufferRangePatchData,
            ref JobRanges ranges,
            int jobIndex
        )
        {
            while (
                JobsUtility.GetWorkStealingRange(ref ranges, jobIndex, out int begin, out int end)
            )
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                JobsUtility.PatchBufferMinMaxRanges(
                    bufferRangePatchData,
                    UnsafeUtility.AddressOf(ref job),
                    begin,
                    end - begin
                );
#endif
                // A copy that cannot change lets the compiler vectorize the loop.
                int last = end;
                for (int i = begin; i < last; i++)
                {
                    job.Execute(i);
                }
            }
        }
    }

    /// <summary>For source-generated code of jobs that have no plan.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class WorldJobs
    {
        public static JobHandle Schedule<T>(ref T job, JobHandle dependency)
            where T : struct, IWorldJob =>
            JobCount.Once.Schedule(
                JobData.Of(ref job),
                WorldJobProducer<T>.GetReflectionData(),
                dependency
            );

        public static JobHandle ScheduleParallel<T>(
            ref T job,
            int count,
            int batchSize,
            JobHandle dependency
        )
            where T : struct, IWorldJobFor =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        public static JobHandle ScheduleParallel<T, TCount>(
            ref T job,
            NativeList<TCount> count,
            int batchSize,
            JobHandle dependency
        )
            where T : struct, IWorldJobFor
            where TCount : unmanaged =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        public static unsafe JobHandle ScheduleParallel<T>(
            ref T job,
            int* count,
            int batchSize,
            JobHandle dependency
        )
            where T : struct, IWorldJobFor =>
            ScheduleParallel(ref job, JobCount.Of(count, batchSize), dependency);

        static JobHandle ScheduleParallel<T>(ref T job, JobCount count, JobHandle dependency)
            where T : struct, IWorldJobFor =>
            count.Schedule(
                JobData.Of(ref job),
                WorldJobForProducer<T>.GetReflectionData(),
                dependency
            );
    }
}
