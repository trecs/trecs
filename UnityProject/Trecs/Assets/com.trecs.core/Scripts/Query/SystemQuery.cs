using System;
using System.Diagnostics;
using Trecs.Collections;
using Trecs.Internal;
using UnityEngine;

namespace Trecs.Internal
{
    internal enum QueryTermKind
    {
        Tag,
        NoTag,
        Component,
        NoComponent,

        // Of a TagSet or a ComponentTypeIdSet.
        Tags,
        NoTags,
        Components,
        NoComponents,
    }

    /// <summary>
    /// What a query asks for, in the order that the code says it. Fixed buffers, not a FixedList:
    /// Mono runs a FixedList call in dozens of calls.
    /// </summary>
    internal unsafe struct QueryTerms
    {
        const int Capacity = 15;

        fixed byte _kinds[Capacity];
        fixed int _ids[Capacity];
        byte _count;

        public readonly bool Equals(in QueryTerms other)
        {
            if (_count != other._count)
            {
                return false;
            }

            for (int i = 0; i < _count; i++)
            {
                if (_kinds[i] != other._kinds[i] || _ids[i] != other._ids[i])
                {
                    return false;
                }
            }

            return true;
        }

        public override readonly int GetHashCode()
        {
            int hash = _count;
            for (int i = 0; i < _count; i++)
            {
                hash = (hash * 397 ^ _kinds[i]) * 397 ^ _ids[i];
            }

            return hash;
        }

        public readonly bool IsEmpty => _count == 0;

        public readonly int Count => _count;

        public readonly QueryTermKind GetKind(int term) => (QueryTermKind)_kinds[term];

        public readonly int GetId(int term) => _ids[term];

        public void Add(QueryTermKind kind, int id)
        {
            CheckNotFull();
            _kinds[_count] = (byte)kind;
            _ids[_count] = id;
            _count++;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckNotFull()
        {
            if (_count >= Capacity)
                throw new InvalidOperationException($"A query has at most {Capacity} terms");
        }

        public readonly QueryBuilder ToBuilder(WorldAccessor world)
        {
            var builder = world.Query();
            for (int i = 0; i < _count; i++)
            {
                int id = _ids[i];
                builder = (QueryTermKind)_kinds[i] switch
                {
                    QueryTermKind.Tag => builder.WithTags(TagSet.FromTags(new Tag(id))),
                    QueryTermKind.NoTag => builder.WithoutTags(TagSet.FromTags(new Tag(id))),
                    QueryTermKind.Component => builder.WithComponents(MakeComponents(id)),
                    QueryTermKind.NoComponent => builder.WithoutComponents(MakeComponents(id)),
                    QueryTermKind.Tags => builder.WithTags(new TagSet(id)),
                    QueryTermKind.NoTags => builder.WithoutTags(new TagSet(id)),
                    QueryTermKind.Components => builder.WithComponents(
                        new ComponentTypeIdSet(new TypeIdSet(id))
                    ),
                    _ => builder.WithoutComponents(new ComponentTypeIdSet(new TypeIdSet(id))),
                };
            }

            return builder;
        }

        static ComponentTypeIdSet MakeComponents(int id) =>
            new(TypeIdSet.FromMember(new TypeId(id)));
    }
}

namespace Trecs
{
    /// <summary>
    /// Like <see cref="QueryBuilder"/>, for Burst code on the main thread: to schedule a job over,
    /// to count or to iterate. Obtained from <see cref="SystemWorld.Query"/>. A QueryBuilder
    /// converts to it.
    /// </summary>
    public struct SystemQuery
    {
        internal readonly SystemWorld World;

        internal QueryTerms Terms;

        internal SystemQuery(SystemWorld world, QueryTerms terms)
        {
            World = world;
            Terms = terms;
        }

        public static implicit operator SystemQuery(QueryBuilder query) => query.ToSystemQuery();

        /// <summary>C# only.</summary>
        public static implicit operator QueryBuilder(SystemQuery query) => query.ToBuilder();

        public SystemQuery WithTags<T1>()
            where T1 : struct, ITag => With(QueryTermKind.Tag, TypeId<T1>.Value.Value);

        public SystemQuery WithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => WithTags<T1>().WithTags<T2>();

        public SystemQuery WithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => WithTags<T1, T2>().WithTags<T3>();

        public SystemQuery WithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => WithTags<T1, T2, T3>().WithTags<T4>();

        public SystemQuery WithTags(TagSet tags) => With(QueryTermKind.Tags, tags.Id);

        public SystemQuery WithoutTags<T1>()
            where T1 : struct, ITag => With(QueryTermKind.NoTag, TypeId<T1>.Value.Value);

        public SystemQuery WithoutTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => WithoutTags<T1>().WithoutTags<T2>();

        public SystemQuery WithoutTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => WithoutTags<T1, T2>().WithoutTags<T3>();

        public SystemQuery WithoutTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => WithoutTags<T1, T2, T3>().WithoutTags<T4>();

        public SystemQuery WithoutTags(TagSet tags) => With(QueryTermKind.NoTags, tags.Id);

        public SystemQuery WithComponents<T1>()
            where T1 : unmanaged, IEntityComponent =>
            With(QueryTermKind.Component, TypeId<T1>.Value.Value);

        public SystemQuery WithComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent => WithComponents<T1>().WithComponents<T2>();

        public SystemQuery WithComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent => WithComponents<T1, T2>().WithComponents<T3>();

        public SystemQuery WithComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            WithComponents<T1, T2, T3>().WithComponents<T4>();

        public SystemQuery WithoutComponents<T1>()
            where T1 : unmanaged, IEntityComponent =>
            With(QueryTermKind.NoComponent, TypeId<T1>.Value.Value);

        public SystemQuery WithoutComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent =>
            WithoutComponents<T1>().WithoutComponents<T2>();

        public SystemQuery WithoutComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent =>
            WithoutComponents<T1, T2>().WithoutComponents<T3>();

        public SystemQuery WithoutComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            WithoutComponents<T1, T2, T3>().WithoutComponents<T4>();

        public SystemQuery WithComponents(ComponentTypeIdSet components) =>
            With(QueryTermKind.Components, components.Id);

        public SystemQuery WithoutComponents(ComponentTypeIdSet components) =>
            With(QueryTermKind.NoComponents, components.Id);

        /// <inheritdoc cref="QueryBuilder.HasAnyCriteria"/>
        public readonly bool HasAnyCriteria => !Terms.IsEmpty;

        /// <inheritdoc cref="QueryBuilder.InSet{T}"/>
        public readonly SystemSetQuery InSet<T>()
            where T : struct, IEntitySet => new(this, SetId<T>.Value);

        /// <inheritdoc cref="QueryBuilder.InSet(EntitySet)"/>
        public readonly SystemSetQuery InSet(EntitySet entitySet) => new(this, entitySet.Id);

        /// <inheritdoc cref="QueryBuilder.InSet(SetId)"/>
        public readonly SystemSetQuery InSet(SetId setId) => new(this, setId);

        /// <summary>The group matches the criteria: has the tags and components.</summary>
        public readonly bool Matches(GroupIndex group) =>
            Contains(ref World.Data, GroupRange(), group);

        /// <inheritdoc cref="QueryBuilder.Groups"/>
        public readonly ReadOnlyList<GroupIndex> Groups() => ToBuilder().Groups();

        /// <inheritdoc cref="QueryBuilder.GroupSlices"/>
        public readonly SystemGroupSliceIterator GroupSlices() => new(World, GroupRange());

        // C# only.
        readonly QueryBuilder ToBuilder() => Terms.ToBuilder(World.Accessor);

        // Into the world's query groups.
        internal static bool Contains(ref JobSchedulerData data, RangeInt groups, GroupIndex group)
        {
            for (int i = groups.start; i < groups.end; i++)
            {
                if (data.Groups[i].Group == group)
                {
                    return true;
                }
            }

            return false;
        }

        internal readonly RangeInt GroupRange()
        {
            CheckHasCriterion();
            return World.Data.Queries[World.Data.GetQuery(World.Index, Terms)];
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckHasCriterion()
        {
            if (Terms.IsEmpty)
                throw new InvalidOperationException("A query to iterate needs a criterion");
        }

        public readonly int Count()
        {
            return JobPlanScheduler.CountEntities(ref World.Data, World.Index, Terms);
        }

        /// <inheritdoc cref="QueryBuilder.Indices"/>
        public readonly SystemIndexIterator Indices() => new(World, GroupRange());

        /// <inheritdoc cref="QueryBuilder.Handles"/>
        public readonly SystemHandleIterator Handles() => new(Indices(), World);

        /// <inheritdoc cref="QueryBuilder.SingleIndex"/>
        public readonly EntityIndex SingleIndex()
        {
            bool found = TrySingleIndex(out var entity);
            if (!found)
                ThrowNoSingleMatch();
            return entity;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void ThrowNoSingleMatch() =>
            throw new InvalidOperationException("Query matched no entity, or more than one");

        /// <inheritdoc cref="QueryBuilder.TrySingleIndex"/>
        public readonly bool TrySingleIndex(out EntityIndex entity)
        {
            var iterator = Indices();
            entity = iterator.MoveNext() ? iterator.Current : default;
            return !entity.IsNull && !iterator.MoveNext();
        }

        /// <inheritdoc cref="QueryBuilder.SingleHandle"/>
        public readonly EntityHandle SingleHandle() => SingleIndex().ToHandle(World.ToNative());

        /// <inheritdoc cref="QueryBuilder.TrySingleHandle"/>
        public readonly bool TrySingleHandle(out EntityHandle entity)
        {
            bool found = TrySingleIndex(out var index);
            entity = found ? index.ToHandle(World.ToNative()) : default;
            return found;
        }

        internal readonly SystemQuery With(QueryTermKind kind, int id)
        {
            var query = this;
            query.Terms.Add(kind, id);
            return query;
        }
    }

    /// <summary>
    /// Like <see cref="SparseQueryBuilder"/>, for Burst code on the main thread: the entities of a
    /// set in the groups of a query. Iterating waits for the jobs that write the set.
    /// </summary>
    public readonly struct SystemSetQuery
    {
        readonly SystemQuery _query;
        readonly SetId _set;

        internal SystemSetQuery(SystemQuery query, SetId set)
        {
            _query = query;
            _set = set;
        }

        /// <summary>C# only.</summary>
        public static implicit operator SparseQueryBuilder(SystemSetQuery query) =>
            ((QueryBuilder)query._query).InSet(query._set);

        public SystemSetGroupSliceIterator GroupSlices()
        {
            bool isFiltered = _query.HasAnyCriteria;
            return new(
                _query.World,
                _query.World.SyncSetForRead(_set),
                isFiltered ? _query.GroupRange() : default,
                isFiltered
            );
        }

        public SystemSetIndexIterator Indices() => new(GroupSlices());

        public SystemSetHandleIterator Handles() => new(Indices(), _query.World);

        public int Count()
        {
            int count = 0;
            foreach (var _ in Indices())
            {
                count++;
            }

            return count;
        }
    }

    /// <summary>What <see cref="SystemSetQuery.GroupSlices"/> returns: groups with members only.</summary>
    public struct SystemSetGroupSliceIterator
    {
        readonly SystemWorld _world;
        readonly EntitySetStorage _set;

        // Into the world's query groups. Not filtered: every group of the set.
        readonly RangeInt _groups;
        readonly bool _isFiltered;
        int _registered;
        internal SetGroupEntry Entry;

        internal SystemSetGroupSliceIterator(
            SystemWorld world,
            EntitySetStorage set,
            RangeInt groups,
            bool isFiltered
        )
        {
            _world = world;
            _set = set;
            _groups = groups;
            _isFiltered = isFiltered;
            _registered = -1;
            Entry = default;
        }

        public readonly SparseGroupSlice Current => new(Entry.GroupIndex, Entry.Indices);

        public readonly SystemSetGroupSliceIterator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (++_registered < _set._registeredGroups.Length)
            {
                var group = _set._registeredGroups[_registered];
                if (_isFiltered && !SystemQuery.Contains(ref _world.Data, _groups, group))
                {
                    continue;
                }

                Entry = _set._entriesPerGroup[group.Index];
                if (Entry.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>What <see cref="SystemSetQuery.Indices"/> returns.</summary>
    public struct SystemSetIndexIterator
    {
        SystemSetGroupSliceIterator _slices;
        int _count;
        int _index;

        internal SystemSetIndexIterator(SystemSetGroupSliceIterator slices)
        {
            _slices = slices;
            _count = 0;
            _index = 0;
        }

        public readonly EntityIndex Current =>
            new(_slices.Entry.Indices[_index], _slices.Entry.GroupIndex);

        public readonly SystemSetIndexIterator GetEnumerator() => this;

        public bool MoveNext()
        {
            CheckNotMutated();
            _index++;
            while (_index >= _count)
            {
                if (!_slices.MoveNext())
                {
                    return false;
                }

                _count = _slices.Entry.Count;
                _index = 0;
            }

            return true;
        }

        // The entry shares its dictionary with the set, so its count is the live one.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckNotMutated()
        {
            if (!(_count == 0 || _slices.Entry.Count == _count))
                throw new InvalidOperationException(
                    "Set entry mutated during iteration. Add / Remove / Clear on the same set + same group is not allowed while iterating that group. Use the deferred Set<T>().Defer path instead, or stage the mutations in a separate buffer and apply them after the iteration completes."
                );
        }
    }

    /// <summary>What <see cref="SystemSetQuery.Handles"/> returns.</summary>
    public struct SystemSetHandleIterator
    {
        SystemSetIndexIterator _indices;
        readonly NativeWorldAccessor _world;

        internal SystemSetHandleIterator(SystemSetIndexIterator indices, SystemWorld world)
        {
            _indices = indices;
            _world = world.ToNative();
        }

        public readonly EntityHandle Current => _indices.Current.ToHandle(_world);

        public readonly SystemSetHandleIterator GetEnumerator() => this;

        public bool MoveNext() => _indices.MoveNext();
    }

    /// <summary>Like <see cref="IndexQueryIterator"/>, for Burst code on the main thread.</summary>
    public struct SystemIndexIterator
    {
        readonly SystemWorld _world;

        // Into the world's query groups.
        readonly RangeInt _groups;
        int _group;
        GroupIndex _groupIndex;
        int _count;
        int _index;

        internal SystemIndexIterator(SystemWorld world, RangeInt groups)
        {
            _world = world;
            _groups = groups;
            _group = groups.start - 1;
            _groupIndex = default;
            _count = 0;
            _index = 0;
        }

        public readonly EntityIndex Current => new(_index, _groupIndex);

        public readonly SystemIndexIterator GetEnumerator() => this;

        public bool MoveNext()
        {
            _index++;
            while (_index >= _count)
            {
                if (++_group >= _groups.end)
                {
                    return false;
                }

                ref var data = ref _world.Data;
                var group = data.Groups[_group];
                _groupIndex = group.Group;
                _count =
                    group.CountColumn == ComponentTable.NoColumn
                        ? 0
                        : data.Table[group.CountColumn].Count;
                _index = 0;
            }

            return true;
        }
    }

    /// <summary>Like <see cref="DenseGroupSliceIterator"/>, for Burst code on the main thread.</summary>
    public struct SystemGroupSliceIterator
    {
        readonly SystemWorld _world;

        // Into the world's query groups.
        readonly RangeInt _groups;
        int _group;
        GroupIndex _groupIndex;
        int _count;

        internal SystemGroupSliceIterator(SystemWorld world, RangeInt groups)
        {
            _world = world;
            _groups = groups;
            _group = groups.start - 1;
            _groupIndex = default;
            _count = 0;
        }

        public readonly DenseGroupSlice Current => new(_groupIndex, _count);

        public readonly SystemGroupSliceIterator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (++_group < _groups.end)
            {
                ref var data = ref _world.Data;
                var group = data.Groups[_group];
                _count =
                    group.CountColumn == ComponentTable.NoColumn
                        ? 0
                        : data.Table[group.CountColumn].Count;
                if (_count > 0)
                {
                    _groupIndex = group.Group;
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Like <see cref="HandleQueryIterator"/>, for Burst code on the main thread.</summary>
    public struct SystemHandleIterator
    {
        SystemIndexIterator _indices;
        readonly NativeWorldAccessor _world;

        internal SystemHandleIterator(SystemIndexIterator indices, SystemWorld world)
        {
            _indices = indices;
            _world = world.ToNative();
        }

        public readonly EntityHandle Current => _indices.Current.ToHandle(_world);

        public readonly SystemHandleIterator GetEnumerator() => this;

        public bool MoveNext() => _indices.MoveNext();
    }
}
