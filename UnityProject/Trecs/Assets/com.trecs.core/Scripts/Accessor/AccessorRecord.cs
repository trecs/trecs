namespace Trecs.Internal
{
    /// <summary>
    /// Managed data of one accessor, which native code does not need. <see cref="RuntimeJobScheduler"/>
    /// holds it by the index of <see cref="WorldAccessor"/>.
    /// </summary>
    internal sealed class AccessorRecord
    {
        public readonly World World;
        public readonly int Id;
        public readonly AccessorRole Role;
        public readonly bool IsInput;
        public readonly string DebugName;

        // Empty, 0: not known, or a system accessor, which takes its name from the system type.
        public readonly string CreatedAtFile;
        public readonly int CreatedAtLine;

        // The system that gets the world event hooks of this accessor. Null for others.
        public ISystemInternal System;

        public AccessorRecord(
            World world,
            int id,
            AccessorRole role,
            bool isInput,
            string debugName,
            string createdAtFile,
            int createdAtLine
        )
        {
            World = world;
            Id = id;
            Role = role;
            IsInput = isInput;
            DebugName = debugName;
            CreatedAtFile = createdAtFile ?? string.Empty;
            CreatedAtLine = createdAtLine;
        }

        public bool IsFixed => Role == AccessorRole.Fixed;

        public bool IsUnrestricted => Role == AccessorRole.Unrestricted;

        public bool CanMutateSimulation => IsUnrestricted || IsFixed;

        internal AccessorState BuildState(int schedulerIndex) =>
            World.StructuralOps.GetAccessorState(
                Id,
                schedulerIndex,
                (CanMutateSimulation ? AccessorFlags.AllowSimulationMutation : 0)
                    | (IsUnrestricted || !IsFixed ? AccessorFlags.AllowVariableData : 0),
                IsFixed
            );
    }
}
