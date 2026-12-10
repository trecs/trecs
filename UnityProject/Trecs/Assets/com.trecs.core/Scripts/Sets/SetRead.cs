using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Collections;

namespace Trecs
{
    /// <summary>
    /// Read-only set view returned by <see cref="SetAccessor{T}.Read"/>.
    /// The appropriate sync has already been performed — all operations go
    /// directly to the cached native data with no per-call sync or dictionary lookup.
    /// </summary>
    public readonly ref struct SetRead<T>
        where T : struct, IEntitySet
    {
        readonly ConcurrentWorld _world;
        readonly JobSetRead<T> _entries;
        readonly NativeList<GroupIndex> _registeredGroups;

        internal SetRead(in ConcurrentWorld world, in EntitySetStorage set)
        {
            _world = world;
            _entries = new JobSetRead<T>(set);
            _registeredGroups = set._registeredGroups;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(EntityIndex entityIndex) => _entries.Contains(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(EntityHandle entityHandle) =>
            _entries.Contains(entityHandle.ToIndex(_world));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetGroupEntry(GroupIndex group, out SetGroupEntryRead groupEntry) =>
            _entries.TryGetGroupEntry(group, out groupEntry);

        public int Count
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var entriesPerGroup = _entries.EntriesPerGroup;
                int count = 0;
                for (int i = 0; i < _registeredGroups.Length; i++)
                {
                    count += entriesPerGroup[_registeredGroups[i].Index].Count;
                }
                return count;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntitySetIterator GetEnumerator()
        {
            return new EntitySetIterator(_entries.EntriesPerGroup, _registeredGroups);
        }
    }
}
