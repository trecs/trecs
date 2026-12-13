using System;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    internal static class TypeMeta<T>
    {
        [NoAutoStaticsCleanup]
        public static readonly Type Type = typeof(T);
        public static readonly string Name = Type.Name;
        public static readonly bool IsUnmanaged = UnsafeUtility.IsUnmanaged<T>();
    }
}
