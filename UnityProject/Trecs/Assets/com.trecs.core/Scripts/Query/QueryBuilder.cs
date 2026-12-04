using Trecs.Collections;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Fluent builder for dense entity queries. Chain <c>WithTags</c>, <c>WithoutTags</c>,
    /// <c>WithComponents</c>, and <c>WithoutComponents</c> to narrow matching groups, then
    /// terminate with <see cref="Indices"/>, <see cref="GroupSlices"/>, <see cref="SingleHandle"/>,
    /// or <see cref="Count"/> to consume results. Call <see cref="InSet{T}"/> to switch to
    /// sparse (set-filtered) iteration via <see cref="SparseQueryBuilder"/>.
    /// Obtained from <see cref="WorldAccessor.Query"/>.
    /// </summary>
    public ref struct QueryBuilder
    {
        readonly WorldAccessor _world;

        TagSet _positiveTags;
        TagSet _negativeTags;
        ComponentTypeIdSet _positiveComps;
        ComponentTypeIdSet _negativeComps;

        internal QueryBuilder(WorldAccessor world)
        {
            _world = world;
            _positiveTags = default;
            _negativeTags = default;
            _positiveComps = default;
            _negativeComps = default;
        }

        public readonly WorldAccessor World => _world;

        /// <summary>
        /// True when this builder has at least one positive tag, negative tag, positive
        /// component, or negative component constraint applied. Used by source-generated
        /// iteration entry points to fail loud when called with no criteria (the iteration
        /// would otherwise walk every group in the world and crash on the first GetBuffer).
        /// </summary>
        public readonly bool HasAnyCriteria =>
            !_positiveTags.IsNull
            || !_negativeTags.IsNull
            || !_positiveComps.IsNull
            || !_negativeComps.IsNull;

        public QueryBuilder WithTags<T1>()
            where T1 : struct, ITag
        {
            _positiveTags = MergeTags(_positiveTags, TagSet<T1>.Value);
            return this;
        }

        public QueryBuilder WithTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag
        {
            _positiveTags = MergeTags(_positiveTags, TagSet<T1, T2>.Value);
            return this;
        }

        public QueryBuilder WithTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
        {
            _positiveTags = MergeTags(_positiveTags, TagSet<T1, T2, T3>.Value);
            return this;
        }

        public QueryBuilder WithTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag
        {
            _positiveTags = MergeTags(_positiveTags, TagSet<T1, T2, T3, T4>.Value);
            return this;
        }

        public QueryBuilder WithTags(TagSet tags)
        {
            _positiveTags = MergeTags(_positiveTags, tags);
            return this;
        }

        public QueryBuilder WithoutTags<T1>()
            where T1 : struct, ITag
        {
            _negativeTags = MergeTags(_negativeTags, TagSet<T1>.Value);
            return this;
        }

        public QueryBuilder WithoutTags<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag
        {
            _negativeTags = MergeTags(_negativeTags, TagSet<T1, T2>.Value);
            return this;
        }

        public QueryBuilder WithoutTags<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
        {
            _negativeTags = MergeTags(_negativeTags, TagSet<T1, T2, T3>.Value);
            return this;
        }

        public QueryBuilder WithoutTags<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag
        {
            _negativeTags = MergeTags(_negativeTags, TagSet<T1, T2, T3, T4>.Value);
            return this;
        }

        public QueryBuilder WithoutTags(TagSet tags)
        {
            _negativeTags = MergeTags(_negativeTags, tags);
            return this;
        }

        public QueryBuilder WithComponents<T1>()
            where T1 : unmanaged, IEntityComponent
        {
            _positiveComps = MergeComponents(_positiveComps, ComponentTypeIdSet<T1>.Value);
            return this;
        }

        public QueryBuilder WithComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
        {
            _positiveComps = MergeComponents(_positiveComps, ComponentTypeIdSet<T1, T2>.Value);
            return this;
        }

        public QueryBuilder WithComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
        {
            _positiveComps = MergeComponents(_positiveComps, ComponentTypeIdSet<T1, T2, T3>.Value);
            return this;
        }

        public QueryBuilder WithComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent
        {
            _positiveComps = MergeComponents(
                _positiveComps,
                ComponentTypeIdSet<T1, T2, T3, T4>.Value
            );
            return this;
        }

        public QueryBuilder WithComponents(ComponentTypeIdSet components)
        {
            _positiveComps = MergeComponents(_positiveComps, components);
            return this;
        }

        public QueryBuilder WithoutComponents<T1>()
            where T1 : unmanaged, IEntityComponent
        {
            _negativeComps = MergeComponents(_negativeComps, ComponentTypeIdSet<T1>.Value);
            return this;
        }

        public QueryBuilder WithoutComponents<T1, T2>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
        {
            _negativeComps = MergeComponents(_negativeComps, ComponentTypeIdSet<T1, T2>.Value);
            return this;
        }

        public QueryBuilder WithoutComponents<T1, T2, T3>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
        {
            _negativeComps = MergeComponents(_negativeComps, ComponentTypeIdSet<T1, T2, T3>.Value);
            return this;
        }

        public QueryBuilder WithoutComponents<T1, T2, T3, T4>()
            where T1 : unmanaged, IEntityComponent
            where T2 : unmanaged, IEntityComponent
            where T3 : unmanaged, IEntityComponent
            where T4 : unmanaged, IEntityComponent
        {
            _negativeComps = MergeComponents(
                _negativeComps,
                ComponentTypeIdSet<T1, T2, T3, T4>.Value
            );
            return this;
        }

        public QueryBuilder WithoutComponents(ComponentTypeIdSet components)
        {
            _negativeComps = MergeComponents(_negativeComps, components);
            return this;
        }

        /// <summary>
        /// Transitions to a <see cref="SparseQueryBuilder"/> with the given set.
        /// Returns a different builder type because set-filtered iteration is fundamentally
        /// sparse (walking set indices) rather than dense (walking all entities in a group).
        /// Only one set can be applied per query. If you need to intersect multiple sets,
        /// query with one set and check <c>Set&lt;T&gt;().Read.Contains()</c> for the others
        /// inside the loop.
        /// </summary>
        public readonly SparseQueryBuilder InSet<T>()
            where T : struct, IEntitySet
        {
            return new SparseQueryBuilder(
                _world,
                _positiveTags,
                _negativeTags,
                _positiveComps,
                _negativeComps,
                EntitySet<T>.Value.Id
            );
        }

        public readonly SparseQueryBuilder InSet(EntitySet entitySet)
        {
            return new SparseQueryBuilder(
                _world,
                _positiveTags,
                _negativeTags,
                _positiveComps,
                _negativeComps,
                entitySet.Id
            );
        }

        public readonly SparseQueryBuilder InSet(SetId setId)
        {
            return new SparseQueryBuilder(
                _world,
                _positiveTags,
                _negativeTags,
                _positiveComps,
                _negativeComps,
                setId
            );
        }

        /// <summary>
        /// Returns an iterator that yields a transient <see cref="EntityIndex"/> per
        /// matched entity. Low-level — prefer <see cref="Handles"/> in most
        /// code; reach for indices only when you have a hot loop that does multiple
        /// ops per entity and wants to skip the per-call handle-to-index lookup.
        /// </summary>
        public readonly IndexQueryIterator Indices()
        {
            AssertHasAnyCriteria();
            return CreateIterator();
        }

        /// <summary>
        /// Returns an iterator that yields a stable <see cref="EntityHandle"/> per
        /// matched entity. Primary entry point for entity iteration.
        /// </summary>
        public readonly HandleQueryIterator Handles()
        {
            AssertHasAnyCriteria();
            return new HandleQueryIterator(CreateIterator(), _world);
        }

        /// <summary>
        /// Returns a dense group slice iterator for queries without set filters.
        /// Each slice has GroupIndex, Count, and an identity indexer.
        /// </summary>
        public readonly DenseGroupSliceIterator GroupSlices()
        {
            AssertHasAnyCriteria();
            var groups = ResolveGroups();
            return new DenseGroupSliceIterator(_world, groups);
        }

        public readonly ReadOnlyList<GroupIndex> Groups()
        {
            AssertHasAnyCriteria();
            return ResolveGroups();
        }

        public readonly int Count()
        {
            AssertHasAnyCriteria();
            var groups = ResolveGroups();
            return _world.CountEntitiesInGroups(groups);
        }

        /// <summary>
        /// Returns the single matching entity as a stable <see cref="EntityHandle"/>.
        /// Asserts exactly one match. Primary entry point — use
        /// <see cref="SingleIndex"/> only in hot-loop code that wants to skip
        /// the handle conversion.
        /// </summary>
        public readonly EntityHandle SingleHandle() => SingleIndex().ToHandle(_world);

        /// <summary>
        /// Resolves the single matching entity to an <see cref="EntityHandle"/>,
        /// returning false on zero or multiple matches.
        /// </summary>
        public readonly bool TrySingleHandle(out EntityHandle entityHandle)
        {
            if (!TrySingleIndex(out var entityIndex))
            {
                entityHandle = default;
                return false;
            }
            entityHandle = entityIndex.ToHandle(_world);
            return true;
        }

        /// <summary>
        /// Hot-loop variant of <see cref="SingleHandle"/> — returns the matching entity
        /// as a transient <see cref="EntityIndex"/>, skipping the handle conversion.
        /// Only valid within the current submission cycle.
        /// </summary>
        public readonly EntityIndex SingleIndex()
        {
            AssertHasAnyCriteria();
            var iter = CreateIterator();

            var movedFirst = iter.MoveNext();
            TrecsDebugAssert.That(movedFirst, "Query matched no entities");
            var result = iter.Current;
            var movedSecond = iter.MoveNext();
            TrecsDebugAssert.That(
                !movedSecond,
                "Query matched multiple entities, expected exactly one"
            );

            return result;
        }

        /// <summary>
        /// Hot-loop variant of <see cref="TrySingleHandle"/>.
        /// </summary>
        public readonly bool TrySingleIndex(out EntityIndex entityIndex)
        {
            AssertHasAnyCriteria();
            var iter = CreateIterator();

            if (!iter.MoveNext())
            {
                entityIndex = default;
                return false;
            }

            var first = iter.Current;
            if (iter.MoveNext())
            {
                // Multiple matches — caller asked for a single, so don't hand back the first.
                entityIndex = default;
                return false;
            }

            entityIndex = first;
            return true;
        }

        internal readonly SystemQuery ToSystemQuery()
        {
            var terms = new QueryTerms();
            if (!_positiveTags.IsNull)
            {
                terms.Add(QueryTermKind.Tags, _positiveTags.Id);
            }

            if (!_negativeTags.IsNull)
            {
                terms.Add(QueryTermKind.NoTags, _negativeTags.Id);
            }

            if (!_positiveComps.IsNull)
            {
                terms.Add(QueryTermKind.Components, _positiveComps.Id);
            }

            if (!_negativeComps.IsNull)
            {
                terms.Add(QueryTermKind.NoComponents, _negativeComps.Id);
            }

            return new SystemQuery(_world, terms);
        }

        readonly void AssertHasAnyCriteria()
        {
            TrecsAssert.That(
                HasAnyCriteria,
                "Query has no criteria — add at least one WithTags / WithoutTags / WithComponents / WithoutComponents constraint before calling a terminator"
            );
        }

        internal readonly ReadOnlyList<GroupIndex> ResolveGroups()
        {
            var key = new GroupQueryKey(
                _positiveTags,
                _negativeTags,
                _positiveComps,
                _negativeComps
            );

            var groups = _world.WorldInfo.QueryEngine.ResolveGroups(key);

            _world.AssertNoVariableUpdateOnlyGroupsForFixedRole(groups);

            return groups;
        }

        internal readonly IndexQueryIterator CreateIterator()
        {
            var groups = ResolveGroups();
            return new IndexQueryIterator(_world, groups);
        }

        static TagSet MergeTags(TagSet existing, TagSet addition)
        {
            TrecsDebugAssert.That(!addition.IsNull);
            return existing.IsNull ? addition : existing.CombineWith(addition);
        }

        static ComponentTypeIdSet MergeComponents(
            ComponentTypeIdSet existing,
            ComponentTypeIdSet addition
        )
        {
            TrecsDebugAssert.That(!addition.IsNull);
            if (existing.IsNull)
            {
                return addition;
            }
            var result = existing;
            var components = addition.Components;
            for (int i = 0; i < components.Count; i++)
            {
                result = result.Add(components[i]);
            }
            return result;
        }
    }
}
