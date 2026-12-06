#nullable enable

using System;

namespace Trecs
{
    /// <summary>
    /// Assembly-level attribute to configure Trecs source generator behavior.
    /// </summary>
    /// <example>
    /// <code>
    /// [assembly: TrecsSourceGenSettings(ComponentPrefix = "C")]
    /// </code>
    /// </example>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
    public sealed class TrecsSourceGenSettingsAttribute : Attribute
    {
        /// <summary>
        /// When set, the source generator strips this prefix from component type names
        /// when generating property names and variable names.
        /// For example, with ComponentPrefix = "C", a component named "CPosition"
        /// will generate a property named "Position" instead of "CPosition".
        /// Default is null (no prefix stripping).
        /// </summary>
        public string? ComponentPrefix { get; set; }

        /// <summary>
        /// When true, the non-deterministic collection iteration analyzer (TRECS128/129)
        /// flags iteration over Dictionary, HashSet, IDictionary, IReadOnlyDictionary,
        /// NativeHashMap, and NativeHashSet in all code, not just inside fixed-update
        /// ISystem classes.
        /// Default is false (only flag inside fixed-update systems).
        /// </summary>
        public bool GlobalCollectionIterationCheck { get; set; }

        /// <summary>
        /// When true, everything <see cref="RunInBurstAttribute"/> covers runs in Burst unless
        /// it says <c>[RunInBurst(false)]</c>. When false, the default, it runs in C# unless
        /// <c>[RunInBurst]</c> or <c>[BurstCompile]</c> on a type puts it in Burst.
        /// </summary>
        public bool BurstByDefault { get; set; }
    }
}
