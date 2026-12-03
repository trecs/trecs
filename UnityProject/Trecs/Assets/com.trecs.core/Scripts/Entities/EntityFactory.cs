using Trecs.Collections;

namespace Trecs.Internal
{
    static class EntityFactory
    {
        public static (
            IterableDictionary<TypeId, IComponentArray> group,
            int insertionIndex
        ) BuildGroupedEntities(
            GroupIndex groupId,
            DoubleBufferedEntitiesToAdd groupEntitiesToAdd,
            IComponentBuilder[] componentsToBuild
        )
        {
            var group = groupEntitiesToAdd.GetOrCreateCurrentComponentsForGroup(groupId);

            groupEntitiesToAdd.IncrementEntityCount(groupId);

            foreach (var componentBuilder in componentsToBuild)
            {
                AddEntity(group, componentBuilder);
            }

            // The entity's insertion index is the last position in any component array.
            // All component arrays for the same group have the same count.
            int insertionIndex = 0;
            foreach (var (_, componentArray) in group)
            {
                insertionIndex = componentArray.Count - 1;
                break;
            }

            return (group, insertionIndex);
        }

        static void AddEntity(
            IterableDictionary<TypeId, IComponentArray> group,
            IComponentBuilder componentBuilder
        )
        {
            IComponentArray safeDictionary = group.GetOrAdd(
                componentBuilder.TypeId,
                (ref IComponentBuilder cb) => cb.CreateDictionary(1),
                ref componentBuilder
            );

            componentBuilder.BuildEntityAndAddToList(safeDictionary);
        }
    }
}
