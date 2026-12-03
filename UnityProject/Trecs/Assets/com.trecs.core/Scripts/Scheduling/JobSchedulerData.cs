using System;
using Trecs.Collections;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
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
    /// pending, and what the job plans say to fill. Plans and lookups only get added.
    /// Main thread only.
    /// </summary>
    internal struct JobSchedulerData : IDisposable
    {
        readonly AllocatorManager.AllocatorHandle _allocator;

        public ComponentTable Table;
        public JobTracker Tracker;

        // Of the entities. The world's.
        public NativeList<EntityHandleMapElement> HandleMap;
        public NativeList<UnsafeList<int>> HandleIdsByGroup;

        // One per accessor that schedules a plan with a NativeWorldAccessor, and keeps its time up to
        // date. The rest of it is fixed, or shared with the world.
        public UnsafeList<NativeWorldAccessor> Worlds;

        public UnsafeList<JobLookup> Lookups;

        // Of all plans and lookups. Each of them has a range.
        public UnsafeList<JobField> Fields;
        public UnsafeList<JobPlanGroup> Groups;
        public UnsafeList<int> ColumnIndices;

        /// <param name="worldInfo">Null: no component belongs to a column.</param>
        public JobSchedulerData(WorldInfo worldInfo, AllocatorManager.AllocatorHandle allocator)
        {
            _allocator = allocator;
            Table = worldInfo == null ? default : new ComponentTable(worldInfo, allocator);
            HandleMap = default;
            HandleIdsByGroup = default;
            Worlds = new(64, allocator);
            Tracker = new JobTracker(Table, allocator);
            Lookups = new(128, allocator);
            Fields = new(1024, allocator);
            Groups = new(256, allocator);
            ColumnIndices = new(1024, allocator);
        }

        public void Dispose()
        {
            for (int i = 0; i < Lookups.Length; i++)
            {
                Lookups.ElementAt(i).ColumnByGroup.Dispose();
            }

            Lookups.Dispose();
            Fields.Dispose();
            Groups.Dispose();
            ColumnIndices.Dispose();
            Worlds.Dispose();
            Tracker.Dispose();
            if (Table.IsCreated)
            {
                Table.Dispose();
            }
        }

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
