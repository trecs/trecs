using System.Collections.Generic;
using System.ComponentModel;
using Trecs.Collections;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal sealed class WorldAccessorRegistry
    {
        readonly TrecsLog _log;
        readonly IterableDictionary<int, WorldAccessor> _accessorById = new();

        public WorldAccessorRegistry(TrecsLog log)
        {
            _log = log;
        }

        public ReadOnlyIterableDictionary<int, WorldAccessor> AccessorsById => _accessorById;

        public void RegisterById(WorldAccessor accessor)
        {
            _accessorById.Add(accessor.Id, accessor);
            _log.Trace("Registered accessor '{0}' with id {1}", accessor.DebugName, accessor.Id);
        }

        public WorldAccessor GetAccessorById(int id) => _accessorById[id];
    }
}
