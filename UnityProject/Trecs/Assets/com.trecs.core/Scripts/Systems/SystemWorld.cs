using System.ComponentModel;
using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Burst;
using Unity.Jobs;

namespace Trecs
{
    /// <summary>
    /// A <see cref="WorldAccessor"/> for Burst code on the main thread: what a system that is a
    /// struct has as its World, and what jobs get scheduled with. A WorldAccessor converts to it.
    /// Valid as long as the world lives, and up to date while the system it belongs to runs.
    /// </summary>
    public readonly unsafe struct SystemWorld
    {
        readonly JobSchedulerData* _data;

        internal readonly int Index;

        internal SystemWorld(RuntimeJobScheduler scheduler, int index)
        {
            _data = (JobSchedulerData*)Unsafe.AsPointer(ref scheduler.Data);
            Index = index;
        }

        public bool IsCreated => _data != null;

        /// <summary>For C# only, such as in OnReady and OnShutdown. Null: not created.</summary>
        public WorldAccessor Accessor => IsCreated ? _data->Calls.GetWorld(Index) : null;

        /// <inheritdoc cref="WorldAccessor.DeltaTime"/>
        public float DeltaTime => ToNative().DeltaTime;

        /// <inheritdoc cref="WorldAccessor.ElapsedTime"/>
        public float ElapsedTime => ToNative().ElapsedTime;

        /// <inheritdoc cref="WorldAccessor.Frame"/>
        public int Frame => ToNative().Frame;

        /// <inheritdoc cref="WorldAccessor.FixedFrame"/>
        public int FixedFrame => ToNative().FixedFrame;

        internal ref JobSchedulerData Data => ref *_data;

        public static implicit operator SystemWorld(WorldAccessor world) => world.ToSystemWorld();

        public NativeWorldAccessor ToNative() => _data->Worlds[Index];

        public SystemQuery Query() => new(this, default);

        /// <inheritdoc cref="WorldAccessor.GlobalComponent"/>
        public SystemGlobalComponent<T> GlobalComponent<T>()
            where T : unmanaged, IEntityComponent => new(this);

        /// <summary>The job completes at the next phase boundary, like one that Trecs scheduled.</summary>
        public void TrackExternalJob(JobHandle handle) =>
            _data->Tracker.Track(new PendingJob { Handle = handle });

        /// <summary>For source-generated code, after Burst code returns to C#.</summary>
        [BurstDiscard]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public void ThrowIfFailed()
        {
            if (_data->HasFailed)
            {
                _data->Calls.ThrowFailure();
            }
        }
    }

    /// <summary>
    /// Like <see cref="ComponentAccessor{T}"/>, of the global entity, for Burst code on the main
    /// thread: waits for the jobs that use the component.
    /// </summary>
    public readonly struct SystemGlobalComponent<T>
        where T : unmanaged, IEntityComponent
    {
        readonly SystemWorld _world;

        internal SystemGlobalComponent(SystemWorld world)
        {
            _world = world;
        }

        public ref readonly T Read
        {
            get
            {
                ref var data = ref _world.Data;
                int column = FindColumn(isWrite: false);
                data.Tracker.CompleteForRead(column);
                return ref GetValue(column);
            }
        }

        public ref T Write
        {
            get
            {
                ref var data = ref _world.Data;
                int column = FindColumn(isWrite: true);
                data.Tracker.CompleteForWrite(column);
                return ref GetValue(column);
            }
        }

        int FindColumn(bool isWrite)
        {
            int column = _world.Data.GetGlobalColumn(_world.Index, TypeId<T>.Value, isWrite);
            _world.ThrowIfFailed();

            // Only Burst code gets here after a failure, and has no value to go on with.
            TrecsAssert.That(
                column != ComponentTable.NoColumn,
                "The global entity lacks the component, or this system may not use it"
            );
            return column;
        }

        ref T GetValue(int column) => ref _world.Data.Table[column].Values.Reinterpret<T>()[0];
    }
}
