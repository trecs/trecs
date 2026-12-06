using System;
using Unity.Burst;

namespace Trecs
{
    /// <summary>
    /// Runs code that Trecs generates an entry point for in Burst: the <c>Execute</c>,
    /// <c>OnReady</c> and <c>OnShutdown</c> of a struct system, a static entity callback, a
    /// <c>[WrapAsJob]</c> job or a Trecs job struct. On a type it covers all of these inside the
    /// type. On a method it overrides the type. <c>false</c> keeps the code in C#. The generator
    /// writes <c>[BurstCompile]</c> with these options where Burst needs it.
    /// </summary>
    /// <remarks>
    /// Use this, not <c>[BurstCompile]</c>, on the methods of a system. Burst compiles a static
    /// <c>[BurstCompile]</c> method as a direct call, and a direct call refuses components by
    /// value and <c>in NativeWorldAccessor</c>.
    /// </remarks>
    [AttributeUsage(
        AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method,
        AllowMultiple = false,
        Inherited = false
    )]
    public sealed class RunInBurstAttribute : Attribute
    {
        public RunInBurstAttribute(bool enabled = true) => Enabled = enabled;

        public bool Enabled { get; }

        /// <inheritdoc cref="BurstCompileAttribute.FloatMode"/>
        public FloatMode FloatMode { get; set; }

        /// <inheritdoc cref="BurstCompileAttribute.FloatPrecision"/>
        public FloatPrecision FloatPrecision { get; set; }

        /// <inheritdoc cref="BurstCompileAttribute.CompileSynchronously"/>
        public bool CompileSynchronously { get; set; }

        /// <inheritdoc cref="BurstCompileAttribute.Debug"/>
        public bool Debug { get; set; }

        /// <inheritdoc cref="BurstCompileAttribute.DisableSafetyChecks"/>
        public bool DisableSafetyChecks { get; set; }

        /// <inheritdoc cref="BurstCompileAttribute.OptimizeFor"/>
        public OptimizeFor OptimizeFor { get; set; }
    }
}
