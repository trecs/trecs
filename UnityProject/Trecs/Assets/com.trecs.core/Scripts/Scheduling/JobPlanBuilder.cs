using System;
using System.Collections.Generic;
using System.ComponentModel;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>
    /// Makes the plan of one job type for one accessor and one query. Source-generated code names
    /// the fields to fill.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class JobPlanBuilder
    {
        readonly WorldAccessor _world;
        readonly int _worldIndex;
        readonly string _name;
        readonly FixedList64Bytes<TagSet> _tags;
        readonly List<JobField> _fields = new();

        // Parallel to _fields.
        readonly List<int[]> _columns = new();

        // What the job iterates.
        RangeInt _groups;
        bool _hasGroups;

        /// <param name="query">OwnQuery: of the job's own attributes, or it iterates nothing.</param>
        /// <param name="tags">What the schedule call passes, null where it does not.</param>
        internal JobPlanBuilder(
            WorldAccessor world,
            string name,
            int query,
            FixedList64Bytes<TagSet> tags
        )
        {
            _world = world;
            _worldIndex = world.UpdateSystemWorld().Index;
            _name = name;
            _tags = tags;
            if (query != JobSchedulerData.OwnQuery)
            {
                SetQuery(query);
            }
        }

        ref JobSchedulerData Data => ref _world.JobScheduler.Data;

        public WorldAccessor World => _world;

        /// <param name="own">The query of the job's own attributes.</param>
        public void Iterate(QueryBuilder own)
        {
            if (!_hasGroups)
            {
                SetQuery(Data.AddQuery(own.Groups()));
            }
        }

        /// <param name="parameter">Among the tag parameters of the schedule call.</param>
        /// <param name="own">Of the field itself.</param>
        public TagSet Tags(int parameter, TagSet own = default)
        {
            var passed = _tags[parameter];
            return passed.IsNull ? own
                : own.IsNull ? passed
                : own.CombineWith(passed);
        }

        public void IterationRead<TJob, T>(ref TJob job, ref NativeComponentBufferRead<T> field)
            where TJob : struct
            where T : unmanaged, IEntityComponent
        {
            Add(
                JobFieldKind.IterationRead,
                ref job,
                ref field,
                GetIterationColumns<T>(isWrite: false),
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
                GetIterationColumns<T>(isWrite: true),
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

        public void NativeWorld<TJob>(ref TJob job, ref NativeWorldAccessor field)
            where TJob : struct => Add(JobFieldKind.World, ref job, ref field);

        /// <returns>The plan, among those of the scheduler.</returns>
        internal int Build(IntPtr reflectionData)
        {
            ref var data = ref Data;
            var plan = new JobPlan
            {
                ReflectionData = reflectionData,
                Fields = new RangeInt(data.Fields.Length, _fields.Count),
                Groups = _groups,
                NameId = _world.JobScheduler.GetNameId(_name),
                World = _worldIndex,
            };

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

            data.Plans.Add(plan);
            return data.Plans.Length - 1;
        }

        /// <summary>For an entity callback instead of a job.</summary>
        internal int BuildCallback()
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

        void SetQuery(int query)
        {
            _groups = Data.Queries[query];
            _hasGroups = true;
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

        int[] GetIterationColumns<T>(bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            var groups = new GroupIndex[_groups.length];
            for (int g = 0; g < groups.Length; g++)
            {
                groups[g] = Data.Groups[_groups.start + g].Group;
            }

            return GetColumns<T>(groups, isWrite);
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
