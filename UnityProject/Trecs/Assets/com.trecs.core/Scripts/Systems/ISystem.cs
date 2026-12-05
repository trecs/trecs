using System.ComponentModel;

namespace Trecs
{
    /// <summary>
    /// Core interface implemented by all user systems. Source generation adds a
    /// <c>World</c> property and lifecycle wiring, and calls only the members below that the
    /// system declares. A class runs in C#, with a <see cref="WorldAccessor"/>
    /// as its World. A struct runs in Burst, with a <see cref="SystemWorld"/>. By default systems run in the
    /// <see cref="SystemPhase.Fixed"/> phase — apply <see cref="ExecuteInAttribute"/>
    /// to change the phase.
    /// </summary>
    public interface ISystem
    {
        /// <summary>
        /// Runs once per frame in the system's update phase: in Burst for a struct, in C# for a class.
        /// A system without it only orders other systems or handles entity events, and enabling or
        /// pausing it does nothing.
        /// </summary>
        void Execute() { }

        /// <summary>Runs in C# once the world is built, before the first tick.</summary>
        void OnReady() { }

        /// <summary>Runs in C# when the world is disposed, in reverse order of <see cref="OnReady"/>.</summary>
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
    }

    /// <summary>Source generation adds this to a struct system that has an <c>Execute</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IExecuteInBurst
    {
        void ExecuteInBurst();
    }

    /// <summary>Source generation adds this to a class system that has an <c>Execute</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IExecuteInCSharp
    {
        void ExecuteInCSharp();
    }
}
