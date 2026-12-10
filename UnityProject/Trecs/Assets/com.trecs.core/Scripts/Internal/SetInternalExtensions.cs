using System.Runtime.CompilerServices;

namespace Trecs.Internal
{
    /// <summary>
    /// Extension methods that expose the <see cref="EntityIndex"/>-based
    /// overloads of the public set views (<see cref="SetWrite{T}"/>,
    /// <see cref="SetRead{T}"/>,
    /// <see cref="SetCommandBuffer{T}"/>, <see cref="JobSetRead{T}"/>)
    /// to source-generated code in user assemblies. EntityIndex is internal-only
    /// API; user code should use the <see cref="EntityHandle"/> overloads on
    /// the set views directly.
    /// </summary>
    public static class SetInternalExtensions
    {
        // ── SetWrite<T> ───────────────────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Add<T>(this SetWrite<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Add(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Remove<T>(this SetWrite<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Remove(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Contains<T>(this SetWrite<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Contains(entityIndex);

        // ── SetRead<T> ────────────────────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Contains<T>(this SetRead<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Contains(entityIndex);

        // ── SetCommandBuffer<T> ─────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Add<T>(this SetCommandBuffer<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Add(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Remove<T>(this SetCommandBuffer<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Remove(entityIndex);

        // ── JobSetRead<T> ──────────────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool Contains<T>(this JobSetRead<T> set, EntityIndex entityIndex)
            where T : struct, IEntitySet => set.Contains(entityIndex);
    }
}
