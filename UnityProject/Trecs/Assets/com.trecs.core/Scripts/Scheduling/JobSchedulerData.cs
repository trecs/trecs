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
    /// All that schedules the jobs of a world, for Burst code: what is where, which jobs are
    /// pending, and what the job plans say to fill. Plans, queries and lookups only get added.
    /// Main thread only.
    /// </summary>
    internal struct JobSchedulerData : IDisposable
    {
        public const int OwnQuery = -1;

        readonly AllocatorManager.AllocatorHandle _allocator;

        public ComponentTable Table;
        public JobTracker Tracker;

        // Of the entities. The world's.
        public NativeList<EntityHandleMapElement> HandleMap;
        public NativeList<UnsafeList<int>> HandleIdsByGroup;

        // One per accessor that schedules or runs a struct system, and keeps its time up to date.
        // The rest of it is fixed, or shared with the world.
        public UnsafeList<NativeWorldAccessor> Worlds;

        public UnsafeList<JobPlan> Plans;
        public UnsafeHashMap<JobPlanKey, int> PlanIndices;

        // Into Groups.
        public UnsafeList<RangeInt> Queries;
        public UnsafeHashMap<QueryKey, int> QueryIndices;

        // Of main-thread component access. A world's role rules hold for its life, so a column found once stays allowed.
        public UnsafeHashMap<ColumnKey, int> AccessColumns;

        public UnsafeList<JobLookup> Lookups;

        // Of all plans, queries and lookups. Each of them has a range.
        public UnsafeList<JobField> Fields;
        public UnsafeList<JobPlanGroup> Groups;
        public UnsafeList<int> ColumnIndices;

        public EntityCallbackRegistry Callbacks;

        // The world's streams: one place, so that every accessor and system draws from it.
        public Rng FixedRng;
        public Rng VariableRng;

        // The world's. Set once the systems are known.
        public SystemEnableBits EnableBits;

        // The world's sets.
        public NativeHashMap<SetId, EntitySetStorage> Sets;

        /// <summary>The input heap's table, for reads of input pointers on the main thread in Burst.</summary>
        public InputNativeUniqueResolver InputResolver;

        public readonly NativeSchedulerCalls Calls;

        // A failure that C# did not throw yet. A byte, as in JobTracker.
        byte _hasFailed;

        /// <param name="worldInfo">Null: no component belongs to a column.</param>
        public JobSchedulerData(
            WorldInfo worldInfo,
            NativeSchedulerCalls calls,
            AllocatorManager.AllocatorHandle allocator
        )
        {
            _allocator = allocator;
            Calls = calls;
            _hasFailed = 0;
            Table = worldInfo == null ? default : new ComponentTable(worldInfo, allocator);
            HandleMap = default;
            HandleIdsByGroup = default;
            FixedRng = default;
            VariableRng = default;
            EnableBits = default;
            Sets = default;
            InputResolver = default;
            Worlds = new(64, allocator);
            Tracker = new JobTracker(Table, allocator);
            Plans = new(256, allocator);
            PlanIndices = new(256, allocator);
            Queries = new(64, allocator);
            QueryIndices = new(64, allocator);
            AccessColumns = new(64, allocator);
            Lookups = new(128, allocator);
            Fields = new(1024, allocator);
            Groups = new(256, allocator);
            ColumnIndices = new(1024, allocator);
            Callbacks = new EntityCallbackRegistry(allocator);
        }

        public void Dispose()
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
            Fields.Dispose();
            Groups.Dispose();
            ColumnIndices.Dispose();
            Callbacks.Dispose();
            Worlds.Dispose();
            Tracker.Dispose();
            if (Table.IsCreated)
            {
                Table.Dispose();
            }
        }

        public bool HasFailed
        {
            readonly get => _hasFailed != 0;
            set => _hasFailed = (byte)(value ? 1 : 0);
        }

        /// <returns>False: it failed.</returns>
        public bool TryGetPlan(in JobScheduleRequest request, out JobPlan plan)
        {
            plan = default;
            var key = new JobPlanKey
            {
                World = request.World,
                JobType = request.JobType,
                Query = OwnQuery,
                Tags = request.Tags,
            };
            if (request.HasQuery && !TryGetQuery(request.World, request.Query, out key.Query))
            {
                return false;
            }

            if (!TryGetPlan(key, out int index))
            {
                return false;
            }

            plan = Plans[index];
            return true;
        }

        /// <returns>False: it failed.</returns>
        public bool TryGetPlan(in JobPlanKey key, out int index)
        {
            if (!PlanIndices.TryGetValue(key, out index))
            {
                index = Calls.MakePlan(key);
                if (index < 0)
                {
                    return false;
                }

                PlanIndices.Add(key, index);
            }

            return true;
        }

        /// <returns>False: it failed.</returns>
        public bool TryGetQuery(int world, in QueryTerms terms, out int query)
        {
            var key = new QueryKey { World = world, Terms = terms };
            if (!QueryIndices.TryGetValue(key, out query))
            {
                query = Calls.MakeQuery(key);
                if (query < 0)
                {
                    return false;
                }

                QueryIndices.Add(key, query);
            }

            return true;
        }

        public int AddQuery(ReadOnlyList<GroupIndex> groups)
        {
            var range = new RangeInt(Groups.Length, groups.Count);
            foreach (var group in groups)
            {
                Groups.Add(
                    new JobPlanGroup { Group = group, CountColumn = Table.FindFirst(group) }
                );
            }

            Queries.Add(range);
            return Queries.Length - 1;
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

        /// <param name="group">Null: the global entity's group.</param>
        /// <returns>The column of a component in a group. NoColumn: it failed.</returns>
        public int GetAccessColumn(int world, GroupIndex group, TypeId component, bool isWrite)
        {
            var key = new ColumnKey
            {
                World = world,
                Group = group,
                Component = component,
                IsWrite = (byte)(isWrite ? 1 : 0),
            };
            if (!AccessColumns.TryGetValue(key, out int column))
            {
                column = Calls.FindColumn(key);
                AccessColumns.Add(key, column);
            }

            return column;
        }

        public readonly void Fail(JobPlanError error, in JobPlan plan) => Calls.Fail(error, plan);

        public int AddLookup(int resource, ReadOnlyList<GroupIndex> groups)
        {
            var lookup = new JobLookup
            {
                Columns = new RangeInt(ColumnIndices.Length, 0),
                ColumnByGroup = new(Table.GroupCount, _allocator),
            };
            lookup.ColumnByGroup.AddReplicate(ComponentTable.NoColumn, Table.GroupCount);
            foreach (var group in groups)
            {
                int column = Table.Find(resource, group);
                if (column != ComponentTable.NoColumn)
                {
                    ColumnIndices.Add(column);
                    lookup.Columns.length++;
                    lookup.ColumnByGroup[group.Index] = column;
                }
            }

            Lookups.Add(lookup);
            return Lookups.Length - 1;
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

        public unsafe NativeEntityHandleBuffer GetHandleBuffer(GroupIndex group)
        {
            var ids = HandleIdsByGroup[group.Index];
            return ids.IsCreated
                ? new NativeEntityHandleBuffer(
                    new NativeBuffer<int>(ids.Ptr, ids.Length),
                    NativeBuffer<EntityHandleMapElement>.FromNativeList(HandleMap)
                )
                : default;
        }
    }
}
