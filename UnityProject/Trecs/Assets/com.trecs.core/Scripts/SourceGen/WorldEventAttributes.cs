using System;

namespace Trecs
{
    /// <summary>
    /// Makes a method of a system a hook of a world event: it runs on the system each time the
    /// event fires, for as long as the world lives. The method takes no parameters. In a struct
    /// system it runs in Burst where <c>Execute</c> would, see <see cref="RunInBurstAttribute"/>.
    /// A method can have several of these attributes. Hooks and <c>World.Events</c> observers of one event run by ascending
    /// priority, then in registration order.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnSubmissionStartedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <summary>
        /// Whether the system registers it, after its <c>OnReady</c> and for as long as the world
        /// lives. Else call the generated <c>Register[Method]()</c>, which registers the events of
        /// the method that set this to false and returns a subscription that unregisters on dispose.
        /// </summary>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnSubmissionCompletedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnDeserializeStartedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnDeserializeCompletedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnFixedUpdateStartedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnFixedUpdateCompletedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnVariableUpdateStartedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnVariableUpdateCompletedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }

    /// <inheritdoc cref="OnSubmissionStartedAttribute"/>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnInputsAppliedAttribute : Attribute
    {
        public int Priority { get; set; }

        /// <inheritdoc cref="OnSubmissionStartedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }
}
