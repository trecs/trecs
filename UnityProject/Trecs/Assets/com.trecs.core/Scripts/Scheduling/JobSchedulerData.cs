using System;
using Trecs.Collections;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    internal struct JobPlanKey : IEquatable<JobPlanKey>
    {
        public int World;
        public int JobType;

        // JobSchedulerData.OwnQuery: of the job's own attributes.
        public int Query;

        // As the schedule call passes them.
        public FixedList64Bytes<TagSet> Tags;

        public readonly bool Equals(JobPlanKey other) =>
            World == other.World
            && JobType == other.JobType
            && Query == other.Query
            && Tags == other.Tags;

        public override readonly int GetHashCode() =>
            ((Tags.GetHashCode() * 397 ^ World) * 397 ^ JobType) * 397 ^ Query;
    }

    internal struct QueryKey : IEquatable<QueryKey>
    {
        public int World;
        public QueryTerms Terms;

        public readonly bool Equals(QueryKey other) =>
            World == other.World && Terms.Equals(other.Terms);

        public override readonly int GetHashCode() => Terms.GetHashCode() * 397 ^ World;
    }

    internal struct ColumnKey : IEquatable<ColumnKey>
    {
        public int World;

        // Null: the global entity's group.
        public GroupIndex Group;
        public TypeId Component;
        public byte IsWrite;

        public readonly bool Equals(ColumnKey other) =>
            World == other.World
            && Group == other.Group
            && Component == other.Component
            && IsWrite == other.IsWrite;

        public override readonly int GetHashCode() =>
            ((Component.GetHashCode() * 397 ^ Group.GetHashCode()) * 397 ^ World) * 2 + IsWrite;
    }

    /// <summary>A component across a fixed list of groups, for lookups in jobs.</summary>
    internal struct JobLookup
    {
        // Into ColumnIndices: the groups that have the component.
        public RangeInt Columns;

        // [group]: its column, NoColumn if not in the lookup. Running jobs point into it.
        public UnsafeList<int> ColumnByGroup;
    }

    /// <summary>
    /// The clocks of a world. The runner writes them only while no job runs. A handle reads the
    /// clock of its phase: fixed for a fixed accessor in a system, variable for any other in a
    /// system, none outside systems.
    /// </summary>
    internal struct WorldTime
    {
        public int FixedFrame;
        public float FixedDeltaTime;
        public float FixedElapsedTime;
        public int VariableFrame;
        public float VariableDeltaTime;
        public float VariableElapsedTime;

        // InterpolatedFixedElapsedTime minus FixedElapsedTime. In [-FixedDeltaTime, 0) after a
        // catch-up; 0 shows the newest fixed state. Presentation state: not serialized.
        public float InterpolationOffset;

        public byte IsExecutingSystems;

        // 1: fixed-phase DeltaTime and ElapsedTime are NaN, so that arithmetic on them shows.
        public byte PoisonFixedTime;

        public readonly float DeltaTime(bool isFixed) =>
            IsExecutingSystems == 0 ? 0f
            : !isFixed ? VariableDeltaTime
            : PoisonFixedTime != 0 ? float.NaN
            : FixedDeltaTime;

        public readonly float ElapsedTime(bool isFixed) =>
            IsExecutingSystems == 0 ? 0f
            : !isFixed ? VariableElapsedTime
            : PoisonFixedTime != 0 ? float.NaN
            : FixedElapsedTime;

        // Outside systems: the deterministic fixed frame.
        public readonly int Frame(bool isFixed) =>
            IsExecutingSystems != 0 && !isFixed ? VariableFrame : FixedFrame;
    }

    /// <summary>
    /// All that schedules the jobs of a world, for Burst code: what is where, which jobs are
    /// pending, and what the job plans say to fill. Plans, queries and lookups only get added.
    /// Main thread only.
    /// </summary>
    internal struct JobSchedulerData : IDisposable
    {
        public const int OwnQuery = -1;

        readonly AllocatorManager.AllocatorHandle _allocator;

        public ComponentTable Table;
        public GroupFacts Facts;
        public JobTracker Tracker;

        // Of the entities. The world's.
        public NativeList<EntityHandleMapElement> HandleMap;
        public NativeList<UnsafeList<int>> HandleIdsByGroup;

        // One per accessor that schedules or runs a struct system, and keeps its time up to date.
        // The rest of it is fixed, or shared with the world.
        public UnsafeList<ConcurrentWorld> Worlds;

        // [world]: its accessor's debug name, for messages.
        public UnsafeList<FixedString64Bytes> WorldNames;

        public UnsafeList<JobPlan> Plans;
        public UnsafeHashMap<JobPlanKey, int> PlanIndices;

        // Into Groups.
        public UnsafeList<RangeInt> Queries;
        public UnsafeHashMap<QueryKey, int> QueryIndices;

        // Of main-thread component access. A world's role rules hold for its life, so a column found once stays allowed.
        public UnsafeHashMap<ColumnKey, int> AccessColumns;

        // Each component access that a world's main-thread code or plans found a column for,
        // once each. World drains it into the access recorder. Checks only.
        public UnsafeList<ColumnKey> AccessLog;

        // 1: a main-thread access that completes a job logs a warning. Checks only.
        public byte WarnOnJobSyncPoints;

        public UnsafeList<JobLookup> Lookups;

        // (resource << 32 | tag set id): a lookup of the plans.
        public UnsafeHashMap<long, int> LookupIndices;

        // Of all plans, queries and lookups. Each of them has a range.
        public UnsafeList<JobField> Fields;
        public UnsafeList<JobPlanGroup> Groups;
        public UnsafeList<int> ColumnIndices;

        public EntityCallbackRegistry Callbacks;

        // The world's streams: one place, so that every accessor and system draws from it.
        public Rng FixedRng;
        public Rng VariableRng;

        // The runner's clocks. Every handle reads them, also in jobs.
        public WorldTime Time;

        // While a fixed system executes: its accessor, the only one that may touch ECS state, so
        // that no service smuggles non-deterministic state into the simulation. Else 0.
        public int ExecutingAccessorId;

        // The world's. Set once the systems are known.
        public SystemEnableBits EnableBits;

        // The world's sets.
        public NativeHashMap<SetId, EntitySetStorage> Sets;

        /// <summary>GCHandle of the RuntimeJobScheduler, for C# code that has only this.</summary>
        public IntPtr Scheduler;

        /// <summary>The input heap's table, for reads of input pointers on the main thread in Burst.</summary>
        public InputNativeUniqueResolver InputResolver;

        /// <param name="worldInfo">Null: no component belongs to a column.</param>
        public JobSchedulerData(WorldInfo worldInfo, AllocatorManager.AllocatorHandle allocator)
        {
            _allocator = allocator;
            Table = worldInfo == null ? default : new ComponentTable(worldInfo, allocator);
            Facts = worldInfo == null ? default : new GroupFacts(worldInfo, allocator);
            HandleMap = default;
            HandleIdsByGroup = default;
            FixedRng = default;
            VariableRng = default;
            Time = default;
            ExecutingAccessorId = 0;
            EnableBits = default;
            Sets = default;
            InputResolver = default;
            Scheduler = default;
            Worlds = new(64, allocator);
            WorldNames = new(64, allocator);
            AccessLog = new(256, allocator);
            WarnOnJobSyncPoints = 0;
            Tracker = new JobTracker(Table, allocator);
            Plans = new(256, allocator);
            PlanIndices = new(256, allocator);
            Queries = new(64, allocator);
            QueryIndices = new(64, allocator);
            AccessColumns = new(64, allocator);
            Lookups = new(128, allocator);
            LookupIndices = new(128, allocator);
            Fields = new(1024, allocator);
            Groups = new(256, allocator);
            ColumnIndices = new(1024, allocator);
            Callbacks = new EntityCallbackRegistry(allocator);
        }

        public unsafe void Dispose()
        {
            for (int i = 0; i < Lookups.Length; i++)
            {
                Lookups.ElementAt(i).ColumnByGroup.Dispose();
            }

            Plans.Dispose();
            PlanIndices.Dispose();
            Queries.Dispose();
            QueryIndices.Dispose();
            AccessColumns.Dispose();
            Lookups.Dispose();
            LookupIndices.Dispose();
            Fields.Dispose();
            Groups.Dispose();
            ColumnIndices.Dispose();
            Callbacks.Dispose();
            for (int i = 0; i < Worlds.Length; i++)
            {
                AllocatorManager.Free(Worlds.Allocator, Worlds[i].State);
            }

            Worlds.Dispose();
            WorldNames.Dispose();
            AccessLog.Dispose();
            Tracker.Dispose();
            if (Table.IsCreated)
            {
                Table.Dispose();
                Facts.Dispose();
            }
        }

        public JobPlan GetPlan(in JobScheduleRequest request)
        {
            var key = new JobPlanKey
            {
                World = request.World,
                JobType = request.JobType,
                Query = request.HasQuery ? GetQuery(request.World, request.Query) : OwnQuery,
                Tags = request.Tags,
            };
            return Plans[GetPlan(key)];
        }

        /// <returns>Its index among the plans.</returns>
        public int GetPlan(in JobPlanKey key)
        {
            if (!PlanIndices.TryGetValue(key, out int index))
            {
                index = JobPlanner.MakePlan(ref this, key);
                PlanIndices.Add(key, index);
            }

            return index;
        }

        /// <returns>Its index among the queries.</returns>
        public int GetQuery(int world, in QueryTerms terms)
        {
            var key = new QueryKey { World = world, Terms = terms };
            if (!QueryIndices.TryGetValue(key, out int query))
            {
                query = JobPlanner.MakeQuery(ref this, world, terms);
                QueryIndices.Add(key, query);
            }

            return query;
        }

        public readonly int CountEntities(int query)
        {
            var range = Queries[query];
            int count = 0;
            for (int g = range.start; g < range.end; g++)
            {
                int column = Groups[g].CountColumn;
                count += column == ComponentTable.NoColumn ? 0 : Table.Columns[column].Count;
            }

            return count;
        }

        /// <returns>The column of a component in a group. NoColumn: the group lacks the component.</returns>
        public int GetAccessColumn(int world, GroupIndex group, TypeId component, bool isWrite)
        {
            var key = new ColumnKey
            {
                World = world,
                Group = group,
                Component = component,
                IsWrite = (byte)(isWrite ? 1 : 0),
            };
            CheckIsExecutingAccessor(world);
            if (!AccessColumns.TryGetValue(key, out int column))
            {
                column = JobPlanner.FindColumn(ref this, world, group, component, isWrite);
                AccessColumns.Add(key, column);
            }

            return column;
        }

        /// <summary>Waits for the jobs that use the column, before main-thread access.</summary>
        public void CompleteForAccess(int world, int column, bool isWrite)
        {
            bool completed = isWrite
                ? Tracker.CompleteForWrite(column)
                : Tracker.CompleteForRead(column);
            if (completed)
            {
                WarnSyncPoint(world, column, isWrite);
            }
        }

        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        readonly void WarnSyncPoint(int world, int column, bool isWrite)
        {
#if !TRECS_IS_PROFILING
            if (WarnOnJobSyncPoints == 0)
            {
                return;
            }

            var values = Table[column];
            var name = WorldNames[world];
            var component = Facts.GetComponentName(values.Component);
            var group = Facts.GetName(values.Group);
            if (isWrite)
            {
                Debug.LogWarning(
                    $"Sync point in '{name}': main-thread write access to {component} in group {group} completed outstanding jobs. Consider reordering systems to avoid this."
                );
            }
            else
            {
                Debug.LogWarning(
                    $"Sync point in '{name}': main-thread read access to {component} in group {group} completed outstanding writer job. Consider reordering systems to avoid this."
                );
            }
#endif
        }

        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        public void LogAccess(int world, GroupIndex group, TypeId component, bool isWrite)
        {
            AccessLog.Add(
                new ColumnKey
                {
                    World = world,
                    Group = group,
                    Component = component,
                    IsWrite = (byte)(isWrite ? 1 : 0),
                }
            );
        }

        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckIsExecutingAccessor(int world)
        {
            if (!(ExecutingAccessorId == 0 || Worlds[world].AccessorId == ExecutingAccessorId))
                throw new InvalidOperationException(
                    $"Accessor {Worlds[world].AccessorId} cannot be used during Fixed-role system execute. Only the currently-executing system's own accessor may touch ECS state."
                );
        }

        public int AddLookup(int resource, ReadOnlyList<GroupIndex> groups)
        {
            int lookup = BeginLookup();
            foreach (var group in groups)
            {
                AddLookupGroup(lookup, resource, group);
            }

            return lookup;
        }

        /// <summary>The lookup of a component over the groups with the tags, shared by the plans.</summary>
        /// <param name="resource">-1: no template of the world has the component.</param>
        public int GetLookup(int resource, TagSet tags)
        {
            long key = (long)resource << 32 | (uint)tags.Id;
            if (!LookupIndices.TryGetValue(key, out int lookup))
            {
                lookup = BeginLookup();
                for (int g = 0; g < Facts.Count; g++)
                {
                    var group = GroupIndex.FromIndex(g);
                    if (Facts.HasTags(group, tags))
                    {
                        AddLookupGroup(lookup, resource, group);
                    }
                }

                LookupIndices.Add(key, lookup);
            }

            return lookup;
        }

        int BeginLookup()
        {
            var lookup = new JobLookup
            {
                Columns = new RangeInt(ColumnIndices.Length, 0),
                ColumnByGroup = new(Table.GroupCount, _allocator),
            };
            lookup.ColumnByGroup.AddReplicate(ComponentTable.NoColumn, Table.GroupCount);
            Lookups.Add(lookup);
            return Lookups.Length - 1;
        }

        // The last lookup only: its columns end the column indices.
        void AddLookupGroup(int lookup, int resource, GroupIndex group)
        {
            int column = Table.Find(resource, group);
            if (column != ComponentTable.NoColumn)
            {
                ref var added = ref Lookups.ElementAt(lookup);
                ColumnIndices.Add(column);
                added.Columns.length++;
                added.ColumnByGroup[group.Index] = column;
            }
        }

        public ComponentLookup GetLookup(int lookup) =>
            new(Table.Columns, Lookups[lookup].ColumnByGroup);

        public void IncludeLookup(int lookup, bool isRead)
        {
            var columns = Lookups[lookup].Columns;
            for (int i = columns.start; i < columns.end; i++)
            {
                int column = ColumnIndices[i];
                if (!IsReachable(column))
                {
                    continue;
                }

                if (isRead)
                {
                    Tracker.IncludeRead(column);
                }
                else
                {
                    Tracker.IncludeWrite(column);
                }
            }
        }

        public void CompleteLookup(int lookup, bool isRead)
        {
            var columns = Lookups[lookup].Columns;
            for (int i = columns.start; i < columns.end; i++)
            {
                int column = ColumnIndices[i];
                if (!IsReachable(column))
                {
                    continue;
                }

                if (isRead)
                {
                    Tracker.CompleteForRead(column);
                }
                else
                {
                    Tracker.CompleteForWrite(column);
                }
            }
        }

        public void TrackLookup(int lookup, bool isRead, in PendingJob job)
        {
            var columns = Lookups[lookup].Columns;
            bool isTracked = false;
            for (int i = columns.start; i < columns.end; i++)
            {
                int column = ColumnIndices[i];
                if (!IsReachable(column))
                {
                    continue;
                }

                isTracked = true;
                if (isRead)
                {
                    Tracker.TrackRead(job, column);
                }
                else
                {
                    Tracker.TrackWrite(job, column);
                }
            }

            // It still has to finish by the phase boundary.
            if (!isTracked)
            {
                Tracker.Track(job);
            }
        }

        // An empty group has nothing for a lookup to reach.
        bool IsReachable(int column) => Table[column].ReadableCount > 0;

        public unsafe EntityHandleBuffer GetHandleBuffer(GroupIndex group)
        {
            var ids = HandleIdsByGroup[group.Index];
            return ids.IsCreated
                ? new EntityHandleBuffer(
                    new NativeBuffer<int>(ids.Ptr, ids.Length),
                    NativeBuffer<EntityHandleMapElement>.FromNativeList(HandleMap)
                )
                : default;
        }
    }
}
