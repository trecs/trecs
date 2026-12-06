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

        public void Add(QueryTermKind kind, int id)
        {
            TrecsAssert.That(_count < Capacity, "A query has at most {0} terms", Capacity);
            _kinds[_count] = (byte)kind;
            _ids[_count] = id;
            _count++;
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
        public readonly SparseQueryBuilder InSet<T>()
            where T : struct, IEntitySet => ToBuilder().InSet<T>();

        /// <inheritdoc cref="QueryBuilder.InSet(EntitySet)"/>
        public readonly SparseQueryBuilder InSet(EntitySet entitySet) =>
            ToBuilder().InSet(entitySet);

        /// <inheritdoc cref="QueryBuilder.InSet(SetId)"/>
        public readonly SparseQueryBuilder InSet(SetId setId) => ToBuilder().InSet(setId);

        /// <inheritdoc cref="QueryBuilder.Groups"/>
        public readonly ReadOnlyList<GroupIndex> Groups() => ToBuilder().Groups();

        /// <inheritdoc cref="QueryBuilder.GroupSlices"/>
        public readonly SystemGroupSliceIterator GroupSlices() => new(World, GroupRange());

        // C# only.
        readonly QueryBuilder ToBuilder() => Terms.ToBuilder(World.Accessor);

        readonly RangeInt GroupRange()
        {
            TrecsAssert.That(!Terms.IsEmpty, "A query to iterate needs a criterion");
            bool found = World.Data.TryGetQuery(World.Index, Terms, out int query);
            World.ThrowIfFailed();
            return found ? World.Data.Queries[query] : default;
        }

        public readonly int Count()
        {
            int count = JobPlanScheduler.CountEntities(ref World.Data, World.Index, Terms);
            World.ThrowIfFailed();
            return count;
        }

        /// <inheritdoc cref="QueryBuilder.Indices"/>
        public readonly SystemIndexIterator Indices() => new(World, GroupRange());

        /// <inheritdoc cref="QueryBuilder.Handles"/>
        public readonly SystemHandleIterator Handles() => new(Indices(), World);

        /// <inheritdoc cref="QueryBuilder.SingleIndex"/>
        public readonly EntityIndex SingleIndex()
        {
            bool found = TrySingleIndex(out var entity);
            TrecsAssert.That(found, "Query matched no entity, or more than one");
            return entity;
        }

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
