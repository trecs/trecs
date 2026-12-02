#if !UNITY_6000_5_OR_NEWER
using System;

namespace Unity.Scripting.LifecycleManagement
{
    // No-op stand-ins: before 6000.5 Unity resets no statics, whatever the attribute says.
    [AttributeUsage(
        AttributeTargets.Class
            | AttributeTargets.Struct
            | AttributeTargets.Field
            | AttributeTargets.Property
            | AttributeTargets.Event
    )]
    internal sealed class AutoStaticsCleanupAttribute : Attribute { }

    [AttributeUsage(
        AttributeTargets.Class
            | AttributeTargets.Struct
            | AttributeTargets.Field
            | AttributeTargets.Property
            | AttributeTargets.Event
    )]
    internal sealed class NoAutoStaticsCleanupAttribute : Attribute { }
}
#endif
