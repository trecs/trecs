using System;
using System.Collections.Generic;
using System.ComponentModel;
using Trecs.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>
    /// Makes the plan of one job type for one accessor. Source-generated code names the fields
    /// to fill once per accessor, on the first schedule.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class JobPlanBuilder
    {
        readonly WorldAccessor _world;
        readonly string _name;
        readonly GroupIndex[] _groups;
        readonly List<JobField> _fields = new();

        // Parallel to _fields.
        readonly List<int[]> _columns = new();
        int _nativeWorld = -1;

        JobPlanBuilder(WorldAccessor world, string name, GroupIndex[] groups)
        {
            _world = world;
            _name = name;
            _groups = groups;
        }

        /// <param name="groups">The groups that the job iterates.</param>
        public static JobPlanBuilder Create(
            WorldAccessor world,
            string name,
            ReadOnlyList<GroupIndex> groups
        )
        {
            var copy = new GroupIndex[groups.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = groups[i];
            }

            return new(world, name, copy);
        }

        /// <summary>For a job that does not iterate entities.</summary>
        public static JobPlanBuilder Create(WorldAccessor world, string name) =>
            new(world, name, Array.Empty<GroupIndex>());

        public void IterationRead<TJob, T>(ref TJob job, ref NativeComponentBufferRead<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.IterationRead,
                ref job,
                ref field,
                GetColumns<T>(_groups, isWrite: false),
                GetStaticSafetyId<T>(isWrite: false)
            );
        }

        public void IterationWrite<TJob, T>(ref TJob job, ref NativeComponentBufferWrite<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.IterationWrite,
                ref job,
                ref field,
                GetColumns<T>(_groups, isWrite: true),
                GetStaticSafetyId<T>(isWrite: true)
            );
        }

        public void IterationGroup<TJob>(ref TJob job, ref GroupIndex field)
            where TJob : struct => Add(JobFieldKind.IterationGroup, ref job, ref field);

        public void IterationHandles<TJob>(ref TJob job, ref NativeEntityHandleBuffer field)
            where TJob : struct => Add(JobFieldKind.IterationHandles, ref job, ref field);

        public void IterationOffset<TJob>(ref TJob job, ref int field)
            where TJob : struct => Add(JobFieldKind.IterationOffset, ref job, ref field);

        public void BufferRead<TJob, T>(
            ref TJob job,
            ref NativeComponentBufferRead<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.BufferRead,
                ref job,
                ref field,
                GetBufferColumns<T>(tags, isWrite: false),
                GetStaticSafetyId<T>(isWrite: false)
            );
        }

        public void BufferWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentBufferWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.BufferWrite,
                ref job,
                ref field,
                GetBufferColumns<T>(tags, isWrite: true),
                GetStaticSafetyId<T>(isWrite: true)
            );
        }

        public void Group<TJob>(ref TJob job, ref GroupIndex field, TagSet tags)
            where TJob : struct
        {
            Add(JobFieldKind.Group, ref job, ref field);
            SetGroup(tags);
        }

        public void Handles<TJob>(ref TJob job, ref NativeEntityHandleBuffer field, TagSet tags)
            where TJob : struct
        {
            Add(JobFieldKind.Handles, ref job, ref field);
            SetGroup(tags);
        }

        public void SingleRead<TJob, T>(ref TJob job, ref NativeComponentRead<T> field, TagSet tags)
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.SingleRead,
                ref job,
                ref field,
                GetSingleColumns<T>(tags, isWrite: false),
                GetStaticSafetyId<T>(isWrite: false)
            );
        }

        public void SingleWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.SingleWrite,
                ref job,
                ref field,
                GetSingleColumns<T>(tags, isWrite: true),
                GetStaticSafetyId<T>(isWrite: true)
            );
        }

        public void LookupRead<TJob, T>(
            ref TJob job,
            ref NativeComponentLookupRead<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = NativeComponentLookupRead<T>.StaticSafetyId;
#endif
            Add(JobFieldKind.LookupRead, ref job, ref field, null, staticSafetyId);
            SetLookup<T>(tags);
        }

        public void LookupWrite<TJob, T>(
            ref TJob job,
            ref NativeComponentLookupWrite<T> field,
            TagSet tags
        )
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            int staticSafetyId = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            staticSafetyId = NativeComponentLookupWrite<T>.StaticSafetyId;
#endif
            Add(JobFieldKind.LookupWrite, ref job, ref field, null, staticSafetyId);
            SetLookup<T>(tags);
        }

        public void World<TJob>(ref TJob job, ref NativeWorldAccessor field)
            where TJob : struct
        {
            Add(JobFieldKind.World, ref job, ref field);
            _nativeWorld = _world.JobPlans.GetNativeWorld(_world);
        }

        public JobPlanHandle BuildOnce<TJob>()
            where TJob : struct, IWorldJob => Build(WorldJobProducer<TJob>.GetReflectionData());

        public JobPlanHandle BuildParallel<TJob>()
            where TJob : struct, IWorldJobFor =>
            Build(WorldJobForProducer<TJob>.GetReflectionData());

        /// <summary>For an entity callback instead of a job.</summary>
        public JobPlanHandle BuildCallback()
        {
            for (int f = 0; f < _fields.Count; f++)
            {
                if (_fields[f].Kind is JobFieldKind.IterationRead or JobFieldKind.IterationWrite)
                {
                    TrecsAssert.That(
                        Array.IndexOf(_columns[f], ComponentTable.NoColumn) < 0,
                        "Entity callback {0}: a group that it matches lacks a component that it iterates. Narrow it via tags, or set MatchByComponents = true on its [ForEachEntity].",
                        _name
                    );
                }
            }

            return Build(IntPtr.Zero);
        }

        JobPlanHandle Build(IntPtr reflectionData)
        {
            var scheduler = _world.JobScheduler;
            ref var data = ref scheduler.Data;
            var plan = new JobPlan
            {
                ReflectionData = reflectionData,
                Fields = new RangeInt(data.Fields.Length, _fields.Count),
                Groups = new RangeInt(data.Groups.Length, _groups.Length),
                NameId = scheduler.GetNameId(_name),
                World = _nativeWorld,
            };

            foreach (var group in _groups)
            {
                data.Groups.Add(
                    new JobPlanGroup { Group = group, CountColumn = data.Table.FindFirst(group) }
                );
            }

            for (int f = 0; f < _fields.Count; f++)
            {
                var field = _fields[f];
                field.Columns = new RangeInt(data.ColumnIndices.Length, _columns[f].Length);
                foreach (int column in _columns[f])
                {
                    data.ColumnIndices.Add(column);
                }

                data.Fields.Add(field);
            }

            return new JobPlanHandle(plan, _name);
        }

        unsafe void Add<TJob, TField>(
            JobFieldKind kind,
            ref TJob job,
            ref TField field,
            int[] columns = null,
            int staticSafetyId = 0
        )
            where TJob : struct
            where TField : struct
        {
            _fields.Add(
                new JobField
                {
                    Kind = kind,
                    Offset = (int)(
                        (byte*)UnsafeUtility.AddressOf(ref field)
                        - (byte*)UnsafeUtility.AddressOf(ref job)
                    ),
                    StaticSafetyId = staticSafetyId,
                }
            );
            _columns.Add(columns ?? Array.Empty<int>());
        }

        void SetGroup(TagSet tags)
        {
            var added = _fields[^1];
            added.Group = _world.WorldInfo.GetSingleGroupWithTags(tags);
            _fields[^1] = added;
        }

        void SetLookup<T>(TagSet tags)
            where T : unmanaged, IEntityComponent
        {
            var added = _fields[^1];
            added.Lookup = _world.JobScheduler.GetLookup<T>(
                _world.WorldInfo.GetGroupsWithTagsAndComponents<T>(tags)
            );
            _fields[^1] = added;
        }

        // NoColumn where the group lacks the component: an error only once such a group holds entities.
        int[] GetColumns<T>(GroupIndex[] groups, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var columns = new int[groups.Length];
            for (int g = 0; g < groups.Length; g++)
            {
                columns[g] = _world.GetColumnForJobPlan<T>(groups[g], isWrite);
            }

            return columns;
        }

        int[] GetBufferColumns<T>(TagSet tags, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var group = _world.WorldInfo.GetSingleGroupWithTags(tags);
            var columns = GetColumns<T>(new[] { group }, isWrite);
            TrecsAssert.That(
                columns[0] != ComponentTable.NoColumn,
                "Job {0}: group {1} lacks component {2}",
                _name,
                group,
                typeof(T)
            );
            return columns;
        }

        int[] GetSingleColumns<T>(TagSet tags, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var candidates = new List<GroupIndex>();
            foreach (var group in _world.WorldInfo.GetGroupsWithTags(tags))
            {
                int column = _world.JobScheduler.Data.Table.Find(
                    ComponentTypeIndex<T>.Value,
                    group
                );
                if (column != ComponentTable.NoColumn)
                {
                    candidates.Add(group);
                }
            }

            return GetColumns<T>(candidates.ToArray(), isWrite);
        }

        static int GetStaticSafetyId<T>(bool isWrite)
            where T : unmanaged, IEntityComponent
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            return isWrite
                ? NativeComponentBufferWrite<T>.StaticSafetyId
                : NativeComponentBufferRead<T>.StaticSafetyId;
#else
            return 0;
#endif
        }
    }
}
