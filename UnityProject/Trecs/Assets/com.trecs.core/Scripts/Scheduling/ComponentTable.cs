using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Trecs.Internal
{
    /// <summary>
    /// One component type in one group: where its values are. The component array keeps it up to
    /// date. Jobs read it through lookups, so it changes only while none runs.
    /// </summary>
    internal struct ComponentColumn
    {
        // One item per value, of the component's type. Not created until the group materializes its arrays.
        public NativeBuffer<byte> Values;
        public int Count;

        // While remove callbacks run: the end of the rows of removed entities, which start at Count.
        public int RemovedEnd;

        public GroupIndex Group;
        public TypeId Component;
        public ColumnFlags Flags;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        public AtomicSafetyHandle Safety;
#endif

        /// <summary>The rows with values: Count, and the rows of removed entities.</summary>
        public readonly int ReadableCount => math.max(Count, RemovedEnd);
    }

    /// <summary>What the role rules of an accessor ask of a column.</summary>
    [Flags]
    internal enum ColumnFlags : byte
    {
        None = 0,
        Constant = 1 << 0,
        Input = 1 << 1,
        VariableUpdateOnly = 1 << 2,
    }

    /// <summary>
    /// Every component column of a world, by index: groups and templates are fixed once the world
    /// is built, so an index is too. Copies share the columns. Main thread only.
    /// </summary>
    internal struct ComponentTable : IDisposable
    {
        /// <summary>The group lacks the component.</summary>
        public const int NoColumn = -1;

        UnsafeList<ComponentColumn> _columns;

        // [resource * _groupCount + group]: index of the column + 1, 0 if the group lacks the component.
        UnsafeList<int> _columnIndices;

        // [group]: index of its first column. One more entry ends the last group.
        UnsafeList<int> _firstColumns;

        // TypeId value: its resource, for each component of a template of the world.
        UnsafeHashMap<int, int> _resourcesByType;

        // [group]: while remove callbacks run, where the rows of its removed entities start.
        UnsafeList<int> _removedStarts;
        int _resourceCount;
        int _groupCount;

        public ComponentTable(WorldInfo worldInfo, AllocatorManager.AllocatorHandle allocator)
        {
            _groupCount = worldInfo.AllGroups.Count;
            _resourceCount = 0;
            for (int g = 0; g < _groupCount; g++)
            {
                foreach (var builder in GetBuilders(worldInfo, g))
                {
                    _resourceCount = Math.Max(_resourceCount, GetResource(builder) + 1);
                }
            }

            _columns = new(256, allocator);
            _columnIndices = new(_resourceCount * _groupCount, allocator);
            _columnIndices.Resize(_resourceCount * _groupCount, NativeArrayOptions.ClearMemory);
            _firstColumns = new(_groupCount + 1, allocator);
            _removedStarts = new(_groupCount, allocator);
            _resourcesByType = new(256, allocator);

            for (int g = 0; g < _groupCount; g++)
            {
                _removedStarts.Add(int.MaxValue);
                _firstColumns.Add(_columns.Length);
                var group = GroupIndex.FromIndex(g);
                var template = worldInfo.GetResolvedTemplateForGroup(group);
                foreach (var builder in template.ComponentBuilders)
                {
                    int resource = GetResource(builder);
                    _resourcesByType.TryAdd(builder.TypeId.Value, resource);
                    _columns.Add(
                        new ComponentColumn
                        {
                            Group = group,
                            Component = builder.TypeId,
                            Flags = GetFlags(template, builder),
                        }
                    );
                    _columnIndices[resource * _groupCount + g] = _columns.Length;
                }
            }
            _firstColumns.Add(_columns.Length);
        }

        public readonly bool IsCreated => _columns.IsCreated;

        public void Dispose()
        {
            _columns.Dispose();
            _columnIndices.Dispose();
            _firstColumns.Dispose();
            _removedStarts.Dispose();
            _resourcesByType.Dispose();
        }

        public readonly int GroupCount => _groupCount;

        /// <summary>Never moves: running jobs point into it.</summary>
        public readonly UnsafeList<ComponentColumn> Columns => _columns;

        /// <summary>[group]: the first row that belongs to a removed entity; int.MaxValue: none does.</summary>
        public readonly UnsafeList<int> RemovedStarts => _removedStarts;

        public ref ComponentColumn this[int column]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _columns.ElementAt(column);
        }

        /// <returns>NoColumn: the group lacks the component, or the resource is a set.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly int Find(int resource, GroupIndex group)
        {
            return group.IsNull || (uint)resource >= (uint)_resourceCount
                ? NoColumn
                : _columnIndices[resource * _groupCount + group.Index] - 1;
        }

        /// <returns>NoColumn: the group lacks the component.</returns>
        public readonly int Find(TypeId component, GroupIndex group) =>
            _resourcesByType.TryGetValue(component.Value, out int resource)
                ? Find(resource, group)
                : NoColumn;

        /// <returns>-1: no template of the world has the component.</returns>
        public readonly int GetResource(TypeId component) =>
            _resourcesByType.TryGetValue(component.Value, out int resource) ? resource : -1;

        /// <summary>
        /// Any column of the group: they all hold the same count. NoColumn: no component, so no
        /// entity to iterate.
        /// </summary>
        public int FindFirst(GroupIndex group)
        {
            int first = _firstColumns[group.Index];
            return first == _firstColumns[group.Index + 1] ? NoColumn : first;
        }

        public void SetValues(int column, NativeBuffer<byte> values, int count)
        {
            ref var changed = ref _columns.ElementAt(column);
            changed.Values = values;
            changed.Count = count;
        }

        /// <summary>The rows from the group's count to <paramref name="end"/> belong to removed entities.</summary>
        public void BeginRemoved(GroupIndex group, int end)
        {
            int first = FindFirst(group);
            if (first != NoColumn)
            {
                _removedStarts[group.Index] = _columns[first].Count;
            }

            SetRemovedEnd(group, end);
        }

        public void EndRemoved(GroupIndex group)
        {
            _removedStarts[group.Index] = int.MaxValue;
            SetRemovedEnd(group, 0);
        }

        void SetRemovedEnd(GroupIndex group, int end)
        {
            for (int i = _firstColumns[group.Index]; i < _firstColumns[group.Index + 1]; i++)
            {
                _columns.ElementAt(i).RemovedEnd = end;
            }
        }

        static ColumnFlags GetFlags(ResolvedTemplate template, IComponentBuilder builder)
        {
            var declaration = template.TryGetComponentDeclaration(builder.ComponentType);
            if (declaration == null)
            {
                return ColumnFlags.None;
            }

            return (declaration.IsConstant ? ColumnFlags.Constant : 0)
                | (declaration.IsInput ? ColumnFlags.Input : 0)
                | (template.IsVariableUpdateOnly(declaration) ? ColumnFlags.VariableUpdateOnly : 0);
        }

        static IComponentBuilder[] GetBuilders(WorldInfo worldInfo, int group) =>
            worldInfo.GetResolvedTemplateForGroup(GroupIndex.FromIndex(group)).ComponentBuilders;

        static int GetResource(IComponentBuilder builder) => ComponentTypeIndex.Of(builder.TypeId);
    }
}
