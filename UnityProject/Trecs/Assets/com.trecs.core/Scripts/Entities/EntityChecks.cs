using System;
using System.Diagnostics;

namespace Trecs.Internal
{
    /// <summary>
    /// Checks of entity indices and handles, gated like <see cref="TrecsAssert"/>. Each throw has
    /// a literal message, so Burst shows it too.
    /// </summary>
    internal static class EntityChecks
    {
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckNotNull(EntityIndex entity)
        {
            if (entity.IsNull)
                throw new InvalidOperationException("The entity index is null");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckHasHandle(int id, int index)
        {
            if (id == 0)
                throw new InvalidOperationException($"The entity at index {index} has no handle");
        }
    }
}
