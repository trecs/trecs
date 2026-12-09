using System;
using System.Diagnostics;

namespace Trecs.Internal
{
    /// <summary>
    /// Checks of heap handles, gated like <see cref="TrecsAssert"/>, and of heap snapshots, in every
    /// build. Each throw has a literal message, so Burst shows it too.
    /// </summary>
    internal static class HeapChecks
    {
        public const int MaxSnapshotCount = int.MaxValue / 8;

        // Runtime check, all builds: snapshot data is external.
        public static void CheckSnapshotRange(long value, long min, long end, string name)
        {
            if (value < min || value >= end)
                throw new TrecsException(
                    $"Heap snapshot: {name} {value} is out of range [{min}, {end})"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckLive(in NativeHeapEntry entry, PtrHandle handle)
        {
            NativeHeapResolver.DecodeHandle(handle, out _, out var generation);
            if (entry.InUse != 1)
                throw new InvalidOperationException($"Heap allocation {handle.Value} is freed");
            if (entry.Generation != generation)
                throw new InvalidOperationException(
                    $"Heap allocation {handle.Value} is stale: its slot has generation {entry.Generation}"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckTypeHash(long handle, int stored, int expected)
        {
            if (stored != expected)
                throw new InvalidOperationException(
                    $"Heap allocation {handle} holds type hash {stored}, not {expected}"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void CheckHandleParts(uint index, uint generation)
        {
            if (index < 1 || index > NativeHeapResolver.MaxIndex)
                throw new InvalidOperationException(
                    $"Handle index {index} is out of range [1, {NativeHeapResolver.MaxIndex}]"
                );
            if (generation < 1 || generation > 0xFF)
                throw new InvalidOperationException(
                    $"Handle generation {generation} is out of range [1, 255]"
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void ThrowNotResolved(long handle) =>
            throw new InvalidOperationException(
                $"Heap allocation {handle} is null, out of range, freed or stale"
            );
    }
}
