using System.ComponentModel;

namespace Trecs
{
    /// <summary>
    /// Core interface implemented by all user systems. Source generation adds a
    /// <c>World</c> property and lifecycle wiring, and calls only the members below that the
    /// system declares. A class has a <see cref="WorldAccessor"/> as its World, a struct a
    /// <see cref="WorldAccessor"/>. <see cref="RunInBurstAttribute"/> on the system puts its static entity callbacks,
    /// its <c>[WrapAsJob]</c> jobs and, in a struct, the three methods below in Burst. By default systems run in the
    /// <see cref="SystemPhase.Fixed"/> phase — apply <see cref="ExecuteInAttribute"/>
    /// to change the phase.
    /// </summary>
    public interface ISystem
    {
        /// <summary>
        /// Runs once per frame in the system's update phase.
        /// A system without it only orders other systems or handles entity events, and enabling or
        /// pausing it does nothing.
        /// </summary>
        void Execute() { }

        /// <summary>Runs once the world is built, before the first tick.</summary>
        void OnReady() { }

        /// <summary>Runs when the world is disposed, in reverse order of <see cref="OnReady"/>.</summary>
        void OnShutdown() { }
    }
}

namespace Trecs.Internal
{
    /// <summary>
    /// Internal interface for framework to manage system lifecycle.
    /// Implemented by source-generated code. Not intended for user code.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface ISystemInternal
    {
        WorldAccessor World { get; set; }

        void Ready();
        void Shutdown();

        /// <summary>Runs an event hook. On a struct, through its box, so the hook changes the system.</summary>
        /// <param name="hook">The index of the hook method among those of the system.</param>
        void OnWorldEvent(int hook);
    }

    /// <summary>Source generation adds this to a struct system that runs its <c>Execute</c> in Burst.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IExecuteInBurst
    {
        void ExecuteInBurst();
    }

    /// <summary>Source generation adds this to a system that has an <c>Execute</c> and runs it in C#.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IExecuteInCSharp
    {
        void ExecuteInCSharp();
    }
}
