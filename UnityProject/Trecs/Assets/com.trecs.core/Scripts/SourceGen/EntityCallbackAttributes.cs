using System;

namespace Trecs
{
    /// <summary>
    /// Makes a <see cref="ForEachEntityAttribute"/> method of a system a callback for added
    /// entities. The criteria of the method say which. A static method runs in Burst, and takes
    /// what it needs of the world as parameters, as one with <see cref="WrapAsJobAttribute"/> does.
    /// An instance method runs in C#.
    /// <para>
    /// Runs on the main thread during submission, once per entity. All the entities that one
    /// submission added to a group are one call into Burst.
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnAddedAttribute : Attribute
    {
        /// <summary>Callbacks of one group run by ascending priority, then in registration order.</summary>
        public int Priority { get; set; }

        /// <summary>
        /// Whether the system registers it, after its <c>OnReady</c> and for as long as the world
        /// lives. Else call the generated <c>Register[Method](world, ...)</c>, which takes the
        /// <see cref="PassThroughArgumentAttribute"/> parameters and returns a subscription that
        /// unregisters on dispose.
        /// </summary>
        public bool AutoRegister { get; set; } = true;
    }

    /// <summary>
    /// Like <see cref="OnAddedAttribute"/>, for removed entities. Their components are still there
    /// to read, also through lookups, but their handles no longer resolve to an entity. A method
    /// can have both attributes, with the same arguments.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class OnRemovedAttribute : Attribute
    {
        /// <inheritdoc cref="OnAddedAttribute.Priority"/>
        public int Priority { get; set; }

        /// <inheritdoc cref="OnAddedAttribute.AutoRegister"/>
        public bool AutoRegister { get; set; } = true;
    }
}
