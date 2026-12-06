using System;
using System.ComponentModel;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    internal enum JobFieldKind : byte
    {
        // Another value in each group job.
        IterationRead,
        IterationWrite,
        IterationGroup,
        IterationHandles,
        IterationOffset,

        // The same value in every group job.
        BufferRead,
        BufferWrite,
        Group,
        Handles,
        SingleRead,
        SingleWrite,
        LookupRead,
        LookupWrite,
        World,
    }

    /// <summary>One field that a schedule fills: where it is in the job, and from what.</summary>
    internal struct JobField
    {
        public JobFieldKind Kind;

        // Bytes from the start of the job.
        public int Offset;

        // Of the container type, for the messages of the safety system.
        public int StaticSafetyId;

        // Buffer, Group, Handles.
        public GroupIndex Group;

        // Into ColumnIndices, where NoColumn says that the group lacks the component.
        // Iteration: [group of the plan]. Buffer: [0]. Single: [candidate group].
        public RangeInt Columns;

        public int Lookup;

        // Single: the column of the one entity, as of the current schedule.
        public int Found;
    }

    internal struct JobPlanGroup
    {
        public GroupIndex Group;

        // Any column of it, for its entity count. NoColumn: it has no components.
        public int CountColumn;
    }

    /// <summary>
    /// What one accessor needs to schedule one type of job over one query. Never stale: groups, templates and
    /// columns are fixed for the life of the world, and columns and lookups update in place.
    /// </summary>
    internal struct JobPlan
    {
        public IntPtr ReflectionData;
        public RangeInt Fields;

        // The groups that the job iterates; none in a job that does not iterate entities.
        public RangeInt Groups;

        public int NameId;

        // Into the worlds of the scheduler.
        public int World;

        /// <summary>Not a job: an entity callback.</summary>
        public readonly bool IsCallback => ReflectionData == IntPtr.Zero;
    }

    /// <summary>
    /// The memory of a job or an entity callback, for code that does not know its type: a schedule
    /// takes it, and Burst has no ref parameter of a type with a bool. Valid while the job stays
    /// where it is.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly unsafe struct JobData
    {
        readonly byte* _start;

        JobData(void* start)
        {
            _start = (byte*)start;
        }

        public ref T As<T>()
            where T : unmanaged => ref *(T*)_start;

        /// <param name="job">On the stack.</param>
        public static JobData Of<T>(ref T job)
            where T : struct => new(UnsafeUtility.AddressOf(ref job));

        internal static JobData Of(void* start) => new(start);

        internal ref T Field<T>(int offset)
            where T : unmanaged => ref *(T*)(_start + offset);

        internal JobsUtility.JobScheduleParameters MakeParameters(
            IntPtr reflectionData,
            JobHandle dependency,
            ScheduleMode mode
        ) => new(_start, reflectionData, dependency, mode);
    }

    internal enum JobPlanError
    {
        None,
        MissingComponent,
        NotSingle,
    }

    internal enum JobCountMode
    {
        Once,
        Known,

        // Read when the job starts.
        Deferred,
    }

    /// <summary>How often a job that does not iterate entities runs.</summary>
    internal unsafe struct JobCount
    {
        JobCountMode _mode;
        int _count;
        int _batchSize;

        // Deferred: what Unity's schedule call takes.
        void* _listData;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        AtomicSafetyHandle _listSafety;
        byte _hasListSafety;
#endif

        public static JobCount Once => default;

        /// <param name="batchSize">0: chosen by the count.</param>
        public static JobCount Of(int count, int batchSize) =>
            new()
            {
                _mode = JobCountMode.Known,
                _count = count,
                _batchSize = batchSize > 0 ? batchSize : JobsUtil.ChooseBatchSize(count),
            };

        public static JobCount Of<T>(NativeList<T> count, int batchSize)
            where T : unmanaged =>
            new()
            {
                _mode = JobCountMode.Deferred,
                _batchSize = batchSize,
                _listData = NativeListUnsafeUtility.GetInternalListDataPtrUnchecked(ref count),
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                _listSafety = NativeListUnsafeUtility.GetAtomicSafetyHandle(ref count),
                _hasListSafety = 1,
#endif
            };

        public static JobCount Of(int* count, int batchSize) =>
            new()
            {
                _mode = JobCountMode.Deferred,
                _batchSize = batchSize,
                // Unity expects a list header: the items, then the count.
                _listData = (byte*)count - sizeof(void*),
            };

        public readonly JobHandle Schedule(
            in JobData job,
            IntPtr reflectionData,
            JobHandle dependency,
            bool isRun
        )
        {
            var parameters = job.MakeParameters(
                reflectionData,
                dependency,
                isRun ? ScheduleMode.Run
                    : _mode == JobCountMode.Once ? ScheduleMode.Single
                    : ScheduleMode.Parallel
            );
            void* listSafety = null;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            var safety = _listSafety;
            if (_hasListSafety != 0)
            {
                listSafety = &safety;
            }
#endif
            return _mode switch
            {
                JobCountMode.Once => JobsUtility.Schedule(ref parameters),
                // Unity runs a job (Run) as one batch.
                JobCountMode.Known => JobsUtility.ScheduleParallelFor(
                    ref parameters,
                    _count,
                    isRun ? Math.Max(_count, 1) : _batchSize
                ),
                _ => JobsUtility.ScheduleParallelForDeferArraySize(
                    ref parameters,
                    _batchSize,
                    _listData,
                    listSafety
                ),
            };
        }
    }

    /// <summary>Stands for any component type: containers have one layout for all of them.</summary>
    internal partial struct AnyComponent : IEntityComponent
    {
        byte _value;
    }

    /// <summary>
    /// Schedules any type of job from its plan: computes the dependencies, fills the fields,
    /// starts the job and tracks it. One Burst call per schedule, for all groups. What fails says
    /// so to <see cref="JobSchedulerData.Fail"/>, since Burst code cannot throw to C#.
    /// </summary>
    [BurstCompile]
    internal static class JobPlanScheduler
    {
        /// <param name="job">Filled in place.</param>
        /// <param name="dependency">In: what the jobs wait for. Out: the jobs.</param>
        [BurstCompile]
        public static void ScheduleGroups(
            ref JobSchedulerData data,
            in JobScheduleRequest request,
            in JobData job,
            ref JobHandle dependency
        )
        {
            if (!data.TryGetPlan(request, out var plan) || !Resolve(ref data, plan))
            {
                return;
            }

            data.Tracker.BeginDependencies(dependency);
            IncludeShared(ref data, plan, isOneJob: false);
            int ownDependencies = data.Tracker.EndSharedDependencies();
            FillShared(ref data, plan, job, request.IsRun);

            JobHandle all = default;
            bool hasScheduled = false;
            int offset = 0;
            for (int g = 0; g < plan.Groups.length; g++)
            {
                int countColumn = data.Groups[plan.Groups.start + g].CountColumn;
                int count =
                    countColumn == ComponentTable.NoColumn ? 0 : data.Table[countColumn].Count;
                if (count == 0)
                {
                    continue;
                }

                data.Tracker.BeginOwnDependencies(ownDependencies);
                if (!IncludeGroup(ref data, plan, g))
                {
                    return;
                }

                FillGroup(ref data, plan, g, offset, job);
                offset += count;

                var handle = Schedule(
                    request,
                    plan,
                    job,
                    JobCount.Of(count, request.BatchSize),
                    data.Tracker.CombineDependencies(ownDependencies)
                );
                if (request.IsRun)
                {
                    continue;
                }

                TrackGroup(ref data, plan, g, MakePending(plan, handle));
                all = hasScheduled ? JobHandle.CombineDependencies(all, handle) : handle;
                hasScheduled = true;
            }

            if (hasScheduled)
            {
                TrackShared(ref data, plan, MakePending(plan, all), isOneJob: false);
                dependency = all;
            }
        }

        /// <inheritdoc cref="ScheduleGroups"/>
        [BurstCompile]
        public static void ScheduleOne(
            ref JobSchedulerData data,
            in JobScheduleRequest request,
            in JobData job,
            ref JobHandle dependency
        )
        {
            if (!data.TryGetPlan(request, out var plan) || !Resolve(ref data, plan))
            {
                return;
            }

            data.Tracker.BeginDependencies(dependency);
            IncludeShared(ref data, plan, isOneJob: true);
            FillShared(ref data, plan, job, request.IsRun);
            FillLookups(ref data, plan, job);
            var handle = Schedule(
                request,
                plan,
                job,
                request.Count,
                data.Tracker.CombineDependencies()
            );
            if (!request.IsRun)
            {
                TrackShared(ref data, plan, MakePending(plan, handle), isOneJob: true);
                dependency = handle;
            }
        }

        /// <summary>In Burst also for C#: Mono runs the hash map slowly.</summary>
        /// <returns>0 also where it failed.</returns>
        [BurstCompile]
        public static int CountEntities(
            ref JobSchedulerData data,
            int world,
            in QueryTerms terms
        ) => data.TryGetQuery(world, terms, out int query) ? data.CountEntities(query) : 0;

        /// <summary>For the entities of one group. No job may run.</summary>
        [BurstCompile]
        public static void FillCallback(
            ref JobSchedulerData data,
            int plan,
            in JobData callback,
            int group
        )
        {
            var found = data.Plans[plan];
            if (Resolve(ref data, found))
            {
                FillShared(ref data, found, callback, isRun: false);
                FillGroup(ref data, found, group, 0, callback);
            }
        }

        static JobHandle Schedule(
            in JobScheduleRequest request,
            in JobPlan plan,
            in JobData job,
            in JobCount count,
            JobHandle dependency
        )
        {
            if (request.IsRun)
            {
                dependency.Complete();
            }

            return count.Schedule(job, plan.ReflectionData, dependency, request.IsRun);
        }

        static PendingJob MakePending(in JobPlan plan, JobHandle handle) =>
            new() { Handle = handle, NameId = plan.NameId };

        static bool Resolve(ref JobSchedulerData data, in JobPlan plan)
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                if (field.Kind is JobFieldKind.SingleRead or JobFieldKind.SingleWrite)
                {
                    field.Found = FindSingle(ref data, field.Columns);
                    if (field.Found == ComponentTable.NoColumn)
                    {
                        data.Fail(JobPlanError.NotSingle, plan);
                        return false;
                    }
                }
            }

            return true;
        }

        static int FindSingle(ref JobSchedulerData data, RangeInt columns)
        {
            int found = ComponentTable.NoColumn;
            for (int i = columns.start; i < columns.end; i++)
            {
                int column = data.ColumnIndices[i];
                int count = data.Table[column].Count;
                if (count == 0)
                {
                    continue;
                }

                if (count > 1 || found != ComponentTable.NoColumn)
                {
                    return ComponentTable.NoColumn;
                }

                found = column;
            }

            return found;
        }

        // The group jobs of one schedule are one job split by group. What they read together, and
        // the lookups, count once for all of them. But each waits for the one before where they
        // write to the same buffer or entity.
        static bool IsPerGroupWrite(JobFieldKind kind, bool isOneJob) =>
            !isOneJob && kind is JobFieldKind.BufferWrite or JobFieldKind.SingleWrite;

        static int GetColumn(ref JobSchedulerData data, in JobField field, int index = 0) =>
            data.ColumnIndices[field.Columns.start + index];

        static void IncludeShared(ref JobSchedulerData data, in JobPlan plan, bool isOneJob)
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                if (!IsPerGroupWrite(field.Kind, isOneJob))
                {
                    IncludeField(ref data, field);
                }
            }
        }

        static void IncludeField(ref JobSchedulerData data, in JobField field)
        {
            switch (field.Kind)
            {
                case JobFieldKind.BufferRead:
                    data.Tracker.IncludeRead(GetColumn(ref data, field));
                    break;
                case JobFieldKind.BufferWrite:
                    data.Tracker.IncludeWrite(GetColumn(ref data, field));
                    break;
                case JobFieldKind.SingleRead:
                    data.Tracker.IncludeRead(field.Found);
                    break;
                case JobFieldKind.SingleWrite:
                    data.Tracker.IncludeWrite(field.Found);
                    break;
                case JobFieldKind.LookupRead:
                    data.IncludeLookup(field.Lookup, isRead: true);
                    break;
                case JobFieldKind.LookupWrite:
                    data.IncludeLookup(field.Lookup, isRead: false);
                    break;
            }
        }

        static bool IncludeGroup(ref JobSchedulerData data, in JobPlan plan, int group)
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                if (field.Kind is JobFieldKind.IterationRead or JobFieldKind.IterationWrite)
                {
                    int column = GetColumn(ref data, field, group);
                    if (column == ComponentTable.NoColumn)
                    {
                        data.Fail(JobPlanError.MissingComponent, plan);
                        return false;
                    }

                    if (field.Kind == JobFieldKind.IterationRead)
                    {
                        data.Tracker.IncludeRead(column);
                    }
                    else
                    {
                        data.Tracker.IncludeWrite(column);
                    }
                }
                else if (IsPerGroupWrite(field.Kind, isOneJob: false))
                {
                    IncludeField(ref data, field);
                }
            }

            return true;
        }

        static void TrackGroup(
            ref JobSchedulerData data,
            in JobPlan plan,
            int group,
            PendingJob job
        )
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                switch (field.Kind)
                {
                    case JobFieldKind.IterationRead:
                        data.Tracker.TrackRead(job, GetColumn(ref data, field, group));
                        break;
                    case JobFieldKind.IterationWrite:
                        data.Tracker.TrackWrite(job, GetColumn(ref data, field, group));
                        break;
                    case JobFieldKind.BufferWrite:
                        data.Tracker.TrackWrite(job, GetColumn(ref data, field));
                        break;
                    case JobFieldKind.SingleWrite:
                        data.Tracker.TrackWrite(job, field.Found);
                        break;
                }
            }
        }

        static void TrackShared(
            ref JobSchedulerData data,
            in JobPlan plan,
            PendingJob job,
            bool isOneJob
        )
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                if (IsPerGroupWrite(field.Kind, isOneJob))
                {
                    continue;
                }

                switch (field.Kind)
                {
                    case JobFieldKind.BufferRead:
                        data.Tracker.TrackRead(job, GetColumn(ref data, field));
                        break;
                    case JobFieldKind.BufferWrite:
                        data.Tracker.TrackWrite(job, GetColumn(ref data, field));
                        break;
                    case JobFieldKind.SingleRead:
                        data.Tracker.TrackRead(job, field.Found);
                        break;
                    case JobFieldKind.SingleWrite:
                        data.Tracker.TrackWrite(job, field.Found);
                        break;
                    case JobFieldKind.LookupRead:
                        data.TrackLookup(field.Lookup, isRead: true, job);
                        break;
                    case JobFieldKind.LookupWrite:
                        data.TrackLookup(field.Lookup, isRead: false, job);
                        break;
                    case JobFieldKind.World:
                        data.Tracker.Track(job);
                        break;
                }
            }
        }

        static void FillShared(
            ref JobSchedulerData data,
            in JobPlan plan,
            in JobData job,
            bool isRun
        )
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                switch (field.Kind)
                {
                    case JobFieldKind.BufferRead:
                    case JobFieldKind.BufferWrite:
                        job.Field<NativeComponentBufferWrite<byte>>(field.Offset) =
                            MakeBuffer<byte>(ref data, field, GetColumn(ref data, field));
                        break;
                    case JobFieldKind.Group:
                        job.Field<GroupIndex>(field.Offset) = field.Group;
                        break;
                    case JobFieldKind.Handles:
                        job.Field<NativeEntityHandleBuffer>(field.Offset) = data.GetHandleBuffer(
                            field.Group
                        );
                        break;
                    case JobFieldKind.SingleRead:
                    case JobFieldKind.SingleWrite:
                        job.Field<NativeComponentWrite<AnyComponent>>(field.Offset) = new(
                            MakeBuffer<AnyComponent>(ref data, field, field.Found),
                            0
                        );
                        break;
                    case JobFieldKind.World:
                        ref var filled = ref job.Field<NativeWorldAccessor>(field.Offset);
                        filled = data.Worlds[plan.World];
                        if (plan.IsCallback)
                        {
                            filled.SetRemovedStarts(data.Table.RemovedStarts);
                        }

                        if (isRun)
                        {
                            filled.MarkOnMainThread();
                        }

                        break;
                }
            }
        }

        static void FillGroup(
            ref JobSchedulerData data,
            in JobPlan plan,
            int group,
            int offset,
            in JobData job
        )
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                switch (field.Kind)
                {
                    case JobFieldKind.IterationRead:
                    case JobFieldKind.IterationWrite:
                        job.Field<NativeComponentBufferWrite<byte>>(field.Offset) =
                            MakeBuffer<byte>(ref data, field, GetColumn(ref data, field, group));
                        break;
                    case JobFieldKind.IterationGroup:
                        job.Field<GroupIndex>(field.Offset) = data.Groups[
                            plan.Groups.start + group
                        ].Group;
                        break;
                    case JobFieldKind.IterationHandles:
                        job.Field<NativeEntityHandleBuffer>(field.Offset) = data.GetHandleBuffer(
                            data.Groups[plan.Groups.start + group].Group
                        );
                        break;
                    case JobFieldKind.IterationOffset:
                        job.Field<int>(field.Offset) = offset;
                        break;
                }
            }

            FillLookups(ref data, plan, job);
        }

        // For each group job anew: jobs do not share the safety handle of a lookup.
        static void FillLookups(ref JobSchedulerData data, in JobPlan plan, in JobData job)
        {
            for (int f = plan.Fields.start; f < plan.Fields.end; f++)
            {
                ref var field = ref data.Fields.ElementAt(f);
                if (field.Kind is JobFieldKind.LookupRead or JobFieldKind.LookupWrite)
                {
                    job.Field<NativeComponentLookupWrite<AnyComponent>>(field.Offset) = new(
                        data.GetLookup(field.Lookup)
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                        ,
                        plan.IsCallback
                            ? data.Tracker.CallbackLookupSafety
                            : data.Tracker.AcquireLookupSafety(),
                        field.StaticSafetyId
#endif
                    );
                }
            }
        }

        static NativeComponentBufferWrite<T> MakeBuffer<T>(
            ref JobSchedulerData data,
            in JobField field,
            int columnIndex
        )
            where T : unmanaged
        {
            ref var column = ref data.Table[columnIndex];
            var values = column.Values.Reinterpret<T>();
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return new NativeComponentBufferWrite<T>(values, column.Safety, field.StaticSafetyId);
#else
            return new NativeComponentBufferWrite<T>(values);
#endif
        }
    }
}
