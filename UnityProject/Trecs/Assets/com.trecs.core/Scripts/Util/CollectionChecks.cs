using System;
using System.Diagnostics;
using Unity.Mathematics;

namespace Trecs.Internal
{
    /// <summary>
    /// Checks of the Trecs collections, gated like <see cref="TrecsAssert"/>. Each throw has a
    /// literal message, so Burst shows it too.
    /// </summary>
    internal static class CollectionChecks
    {
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckIndexInRange(int index, int length)
        {
            if ((uint)index >= (uint)length)
                throw new InvalidOperationException(
                    $"Index {index} is out of range of length {length}"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckInsertIndex(int index, int count)
        {
            if ((uint)index > (uint)count)
                throw new InvalidOperationException(
                    $"Insert index {index} is out of range of count {count}"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckCount(int count, int capacity)
        {
            if ((uint)count > (uint)capacity)
                throw new InvalidOperationException(
                    $"Count {count} is out of range [0, {capacity}]"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckNotFull(int count, int capacity)
        {
            if (count >= capacity)
                throw new InvalidOperationException(
                    $"The collection is full: it holds {capacity} items"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckCapacity(int capacity)
        {
            if (capacity < 0)
                throw new InvalidOperationException($"Capacity {capacity} must not be negative");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckLength(int length)
        {
            if (length < 0)
                throw new InvalidOperationException($"Length {length} must not be negative");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckAlignment(int alignment, int max)
        {
            if (!math.ispow2(alignment))
                throw new InvalidOperationException($"Alignment {alignment} is not a power of two");
            if (alignment > max)
                throw new InvalidOperationException($"Alignment {alignment} exceeds {max}");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void ThrowKeyNotFound() =>
            throw new InvalidOperationException("The key is not in the dictionary");

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void ThrowKeyPresent() =>
            throw new InvalidOperationException("The key is in the dictionary already");
    }
}
