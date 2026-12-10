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

        // The key of the managed query engine. C# only.
        internal readonly GroupQueryKey ToKey()
        {
            TagSet tags = default,
                noTags = default;
            ComponentTypeIdSet components = default,
                noComponents = default;
            for (int i = 0; i < _count; i++)
            {
                int id = _ids[i];
                switch ((QueryTermKind)_kinds[i])
                {
                    case QueryTermKind.Tag:
                        tags = Merge(tags, TagSet.FromTags(new Tag(id)));
                        break;
                    case QueryTermKind.NoTag:
                        noTags = Merge(noTags, TagSet.FromTags(new Tag(id)));
                        break;
                    case QueryTermKind.Tags:
                        tags = Merge(tags, new TagSet(id));
                        break;
                    case QueryTermKind.NoTags:
                        noTags = Merge(noTags, new TagSet(id));
                        break;
                    case QueryTermKind.Component:
                        components = Merge(components, MakeComponents(id));
                        break;
                    case QueryTermKind.NoComponent:
                        noComponents = Merge(noComponents, MakeComponents(id));
                        break;
                    case QueryTermKind.Components:
                        components = Merge(components, new ComponentTypeIdSet(new TypeIdSet(id)));
                        break;
                    default:
                        noComponents = Merge(
                            noComponents,
                            new ComponentTypeIdSet(new TypeIdSet(id))
                        );
                        break;
                }
            }

            return new GroupQueryKey(tags, noTags, components, noComponents);
        }

        static TagSet Merge(TagSet existing, TagSet addition) =>
            existing.IsNull ? addition : existing.CombineWith(addition);

        static ComponentTypeIdSet Merge(ComponentTypeIdSet existing, ComponentTypeIdSet addition)
        {
            if (existing.IsNull)
            {
                return addition;
            }

            var components = addition.Components;
            for (int i = 0; i < components.Count; i++)
            {
                existing = existing.Add(components[i]);
            }

            return existing;
        }

        static ComponentTypeIdSet MakeComponents(int id) =>
            new(TypeIdSet.FromMember(new TypeId(id)));
    }
}

namespace Trecs
{
    /// <summary>
    /// The groups with some tags and components, on the main thread: to schedule a job over, to
    /// count or to iterate. From <see cref="WorldAccessor.Query"/>.
    /// </summary>
    public struct QueryBuilder
    {
        public readonly WorldAccessor World;

        internal QueryTerms Terms;

        internal QueryBuilder(WorldAccessor world, QueryTerms terms)
        {
            World = world;
            Terms = terms;
        }

        public QueryBuilder WithTags<T1>()
            where T1 : struct, ITag => With(QueryTermKind.Tag, TypeId<T1>.Value.Value);

        public QueryBuilder WithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => WithTags<T1>().WithTags<T2>();

        public QueryBuilder WithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => WithTags<T1, T2>().WithTags<T3>();

        public QueryBuilder WithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => WithTags<T1, T2, T3>().WithTags<T4>();

        public QueryBuilder WithTags(TagSet tags) => With(QueryTermKind.Tags, tags.Id);

        public QueryBuilder WithoutTags<T1>()
            where T1 : struct, ITag => With(QueryTermKind.NoTag, TypeId<T1>.Value.Value);

        public QueryBuilder WithoutTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => WithoutTags<T1>().WithoutTags<T2>();

        public QueryBuilder WithoutTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => WithoutTags<T1, T2>().WithoutTags<T3>();

        public QueryBuilder WithoutTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => WithoutTags<T1, T2, T3>().WithoutTags<T4>();

        public QueryBuilder WithoutTags(TagSet tags) => With(QueryTermKind.NoTags, tags.Id);

        public QueryBuilder WithComponents<T1>()
            where T1 : unmanaged, IEntityComponent =>
            With(QueryTermKind.Component, TypeId<T1>.Value.Value);

        public QueryBuilder WithComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent => WithComponents<T1>().WithComponents<T2>();

        public QueryBuilder WithComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent => WithComponents<T1, T2>().WithComponents<T3>();

        public QueryBuilder WithComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            WithComponents<T1, T2, T3>().WithComponents<T4>();

        public QueryBuilder WithoutComponents<T1>()
            where T1 : unmanaged, IEntityComponent =>
            With(QueryTermKind.NoComponent, TypeId<T1>.Value.Value);

        public QueryBuilder WithoutComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent =>
            WithoutComponents<T1>().WithoutComponents<T2>();

        public QueryBuilder WithoutComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent =>
            WithoutComponents<T1, T2>().WithoutComponents<T3>();

        public QueryBuilder WithoutComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            WithoutComponents<T1, T2, T3>().WithoutComponents<T4>();

        public QueryBuilder WithComponents(ComponentTypeIdSet components) =>
            With(QueryTermKind.Components, components.Id);

        public QueryBuilder WithoutComponents(ComponentTypeIdSet components) =>
            With(QueryTermKind.NoComponents, components.Id);

        /// <summary>
        /// True when this builder has at least one positive tag, negative tag, positive
        /// component, or negative component constraint applied. Used by source-generated
        /// iteration entry points to fail loud when called with no criteria (the iteration
        /// would otherwise walk every group in the world and crash on the first GetBuffer).
        /// </summary>
        public readonly bool HasAnyCriteria => !Terms.IsEmpty;

        /// <summary>
        /// Transitions to a <see cref="SparseQueryBuilder"/> with the given set.
        /// Returns a different builder type because set-filtered iteration is fundamentally
        /// sparse (walking set indices) rather than dense (walking all entities in a group).
        /// Only one set can be applied per query. If you need to intersect multiple sets,
        /// query with one set and check <c>Set&lt;T&gt;().Read.Contains()</c> for the others
        /// inside the loop.
        /// </summary>
        public readonly SparseQueryBuilder InSet<T>()
            where T : struct, IEntitySet => new(this, SetId<T>.Value);

        /// <summary>
        /// Transitions to a <see cref="SparseQueryBuilder"/> with the given set.
        /// Returns a different builder type because set-filtered iteration is fundamentally
        /// sparse (walking set indices) rather than dense (walking all entities in a group).
        /// Only one set can be applied per query. If you need to intersect multiple sets,
        /// query with one set and check <c>Set&lt;T&gt;().Read.Contains()</c> for the others
        /// inside the loop.
        /// </summary>
        public readonly SparseQueryBuilder InSet(EntitySet entitySet) => new(this, entitySet.Id);

        /// <summary>
        /// Transitions to a <see cref="SparseQueryBuilder"/> with the given set.
        /// Returns a different builder type because set-filtered iteration is fundamentally
        /// sparse (walking set indices) rather than dense (walking all entities in a group).
        /// Only one set can be applied per query. If you need to intersect multiple sets,
        /// query with one set and check <c>Set&lt;T&gt;().Read.Contains()</c> for the others
        /// inside the loop.
        /// </summary>
        public readonly SparseQueryBuilder InSet(SetId setId) => new(this, setId);

        /// <summary>The group matches the criteria: has the tags and components.</summary>
        public readonly bool Matches(GroupIndex group) =>
            Contains(ref World.Data, GroupRange(), group);

        /// <summary>The groups that match the criteria. C# only.</summary>
        public readonly ReadOnlyList<GroupIndex> Groups()
        {
            CheckHasCriterion();
            var groups = World.WorldInfo.QueryEngine.ResolveGroups(Terms.ToKey());
            World.AssertNoVariableUpdateOnlyGroupsForFixedRole(groups);
            return groups;
        }

        /// <summary>
        /// Returns a dense group slice iterator for queries without set filters.
        /// Each slice has GroupIndex, Count, and an identity indexer.
        /// </summary>
        public readonly DenseGroupSliceIterator GroupSlices() => new(World, GroupRange());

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

        /// <summary>
        /// Returns an iterator that yields a transient <see cref="EntityIndex"/> per
        /// matched entity. Low-level — prefer <see cref="Handles"/> in most
        /// code; reach for indices only when you have a hot loop that does multiple
        /// ops per entity and wants to skip the per-call handle-to-index lookup.
        /// </summary>
        public readonly IndexQueryIterator Indices() => new(World, GroupRange());

        /// <summary>
        /// Returns an iterator that yields a stable <see cref="EntityHandle"/> per
        /// matched entity. Primary entry point for entity iteration.
        /// </summary>
        public readonly HandleQueryIterator Handles() => new(Indices(), World);

        /// <summary>
        /// Hot-loop variant of <see cref="SingleHandle"/> — returns the matching entity
        /// as a transient <see cref="EntityIndex"/>, skipping the handle conversion.
        /// Only valid within the current submission cycle.
        /// </summary>
        public readonly EntityIndex SingleIndex()
        {
            bool found = TrySingleIndex(out var entity);
            if (!found)
                ThrowNoSingleMatch();
            return entity;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal static void ThrowNoSingleMatch() =>
            throw new InvalidOperationException("Query matched no entity, or more than one");

        /// <summary>
        /// Hot-loop variant of <see cref="TrySingleHandle"/>.
        /// </summary>
        public readonly bool TrySingleIndex(out EntityIndex entity)
        {
            var iterator = Indices();
            entity = iterator.MoveNext() ? iterator.Current : default;
            return !entity.IsNull && !iterator.MoveNext();
        }

        /// <summary>
        /// Returns the single matching entity as a stable <see cref="EntityHandle"/>.
        /// Asserts exactly one match. Primary entry point — use
        /// <see cref="SingleIndex"/> only in hot-loop code that wants to skip
        /// the handle conversion.
        /// </summary>
        public readonly EntityHandle SingleHandle() => SingleIndex().ToHandle(World.ToConcurrent());

        /// <summary>
        /// Resolves the single matching entity to an <see cref="EntityHandle"/>,
        /// returning false on zero or multiple matches.
        /// </summary>
        public readonly bool TrySingleHandle(out EntityHandle entity)
        {
            bool found = TrySingleIndex(out var index);
            entity = found ? index.ToHandle(World.ToConcurrent()) : default;
            return found;
        }

        internal readonly QueryBuilder With(QueryTermKind kind, int id)
        {
            var query = this;
            query.Terms.Add(kind, id);
            return query;
        }
    }

    /// <summary>
    /// The entities of a set in the groups of a query, on the main thread. Iterating waits for the jobs that write the set.
    /// </summary>
    public readonly struct SparseQueryBuilder
    {
        readonly QueryBuilder _query;
        readonly SetId _set;

        internal SparseQueryBuilder(QueryBuilder query, SetId set)
        {
            _query = query;
            _set = set;
        }

        public SparseQueryBuilder WithTags<T1>()
            where T1 : struct, ITag => new(_query.WithTags<T1>(), _set);

        public SparseQueryBuilder WithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => new(_query.WithTags<T1, T2>(), _set);

        public SparseQueryBuilder WithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => new(_query.WithTags<T1, T2, T3>(), _set);

        public SparseQueryBuilder WithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => new(_query.WithTags<T1, T2, T3, T4>(), _set);

        public SparseQueryBuilder WithTags(TagSet tags) => new(_query.WithTags(tags), _set);

        public SparseQueryBuilder WithoutTags<T1>()
            where T1 : struct, ITag => new(_query.WithoutTags<T1>(), _set);

        public SparseQueryBuilder WithoutTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => new(_query.WithoutTags<T1, T2>(), _set);

        public SparseQueryBuilder WithoutTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => new(_query.WithoutTags<T1, T2, T3>(), _set);

        public SparseQueryBuilder WithoutTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => new(_query.WithoutTags<T1, T2, T3, T4>(), _set);

        public SparseQueryBuilder WithoutTags(TagSet tags) => new(_query.WithoutTags(tags), _set);

        public SparseQueryBuilder WithComponents<T1>()
            where T1 : unmanaged, IEntityComponent => new(_query.WithComponents<T1>(), _set);

        public SparseQueryBuilder WithComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent => new(_query.WithComponents<T1, T2>(), _set);

        public SparseQueryBuilder WithComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent =>
            new(_query.WithComponents<T1, T2, T3>(), _set);

        public SparseQueryBuilder WithComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            new(_query.WithComponents<T1, T2, T3, T4>(), _set);

        public SparseQueryBuilder WithoutComponents<T1>()
            where T1 : unmanaged, IEntityComponent => new(_query.WithoutComponents<T1>(), _set);

        public SparseQueryBuilder WithoutComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent => new(_query.WithoutComponents<T1, T2>(), _set);

        public SparseQueryBuilder WithoutComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent =>
            new(_query.WithoutComponents<T1, T2, T3>(), _set);

        public SparseQueryBuilder WithoutComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent =>
            new(_query.WithoutComponents<T1, T2, T3, T4>(), _set);

        public WorldAccessor World => _query.World;

        public EntityIndex SingleIndex()
        {
            bool found = TrySingleIndex(out var entity);
            if (!found)
                QueryBuilder.ThrowNoSingleMatch();
            return entity;
        }

        public bool TrySingleIndex(out EntityIndex entity)
        {
            var iterator = Indices();
            entity = iterator.MoveNext() ? iterator.Current : default;
            return !entity.IsNull && !iterator.MoveNext();
        }

        public EntityHandle SingleHandle() => SingleIndex().ToHandle(World.ToConcurrent());

        public bool TrySingleHandle(out EntityHandle entity)
        {
            bool found = TrySingleIndex(out var index);
            entity = found ? index.ToHandle(World.ToConcurrent()) : default;
            return found;
        }

        public SparseGroupSliceIterator GroupSlices()
        {
            bool isFiltered = _query.HasAnyCriteria;
            return new(
                _query.World,
                _query.World.SyncSetForRead(_set),
                isFiltered ? _query.GroupRange() : default,
                isFiltered
            );
        }

        public SparseIndexQueryIterator Indices() => new(GroupSlices());

        public SparseHandleQueryIterator Handles() => new(Indices(), _query.World);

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

    /// <summary>What <see cref="SparseQueryBuilder.GroupSlices"/> returns: groups with members only.</summary>
    public struct SparseGroupSliceIterator
    {
        readonly WorldAccessor _world;
        readonly EntitySetStorage _set;

        // Into the world's query groups. Not filtered: every group of the set.
        readonly RangeInt _groups;
        readonly bool _isFiltered;
        int _registered;
        internal SetGroupEntry Entry;

        internal SparseGroupSliceIterator(
            WorldAccessor world,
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

        public readonly SparseGroupSliceIterator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (++_registered < _set._registeredGroups.Length)
            {
                var group = _set._registeredGroups[_registered];
                if (_isFiltered && !QueryBuilder.Contains(ref _world.Data, _groups, group))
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

    /// <summary>What <see cref="SparseQueryBuilder.Indices"/> returns.</summary>
    public struct SparseIndexQueryIterator
    {
        SparseGroupSliceIterator _slices;
        int _count;
        int _index;

        internal SparseIndexQueryIterator(SparseGroupSliceIterator slices)
        {
            _slices = slices;
            _count = 0;
            _index = 0;
        }

        public readonly EntityIndex Current =>
            new(_slices.Entry.Indices[_index], _slices.Entry.GroupIndex);

        public readonly SparseIndexQueryIterator GetEnumerator() => this;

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

    /// <summary>What <see cref="SparseQueryBuilder.Handles"/> returns.</summary>
    public struct SparseHandleQueryIterator
    {
        SparseIndexQueryIterator _indices;
        readonly ConcurrentWorld _world;

        internal SparseHandleQueryIterator(SparseIndexQueryIterator indices, WorldAccessor world)
        {
            _indices = indices;
            _world = world.ToConcurrent();
        }

        public readonly EntityHandle Current => _indices.Current.ToHandle(_world);

        public readonly SparseHandleQueryIterator GetEnumerator() => this;

        public bool MoveNext() => _indices.MoveNext();
    }

    /// <summary>Like <see cref="IndexQueryIterator"/>, for Burst code on the main thread.</summary>
    public struct IndexQueryIterator
    {
        readonly WorldAccessor _world;

        // Into the world's query groups.
        readonly RangeInt _groups;
        int _group;
        GroupIndex _groupIndex;
        int _count;
        int _index;

        internal IndexQueryIterator(WorldAccessor world, RangeInt groups)
        {
            _world = world;
            _groups = groups;
            _group = groups.start - 1;
            _groupIndex = default;
            _count = 0;
            _index = 0;
        }

        public readonly EntityIndex Current => new(_index, _groupIndex);

        public readonly IndexQueryIterator GetEnumerator() => this;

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
    public struct DenseGroupSliceIterator
    {
        readonly WorldAccessor _world;

        // Into the world's query groups.
        readonly RangeInt _groups;
        int _group;
        GroupIndex _groupIndex;
        int _count;

        internal DenseGroupSliceIterator(WorldAccessor world, RangeInt groups)
        {
            _world = world;
            _groups = groups;
            _group = groups.start - 1;
            _groupIndex = default;
            _count = 0;
        }

        public readonly DenseGroupSlice Current => new(_groupIndex, _count);

        public readonly DenseGroupSliceIterator GetEnumerator() => this;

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
    public struct HandleQueryIterator
    {
        IndexQueryIterator _indices;
        readonly ConcurrentWorld _world;

        internal HandleQueryIterator(IndexQueryIterator indices, WorldAccessor world)
        {
            _indices = indices;
            _world = world.ToConcurrent();
        }

        public readonly EntityHandle Current => _indices.Current.ToHandle(_world);

        public readonly HandleQueryIterator GetEnumerator() => this;

        public bool MoveNext() => _indices.MoveNext();
    }
}
