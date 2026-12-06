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
        public SystemComponent<T> GlobalComponent<T>()
            where T : unmanaged, IEntityComponent => new(this, GroupIndex.Null, 0);

        /// <inheritdoc cref="EntityIndex.Component{T}(WorldAccessor)"/>
        public SystemComponent<T> Component<T>(EntityIndex entity)
            where T : unmanaged, IEntityComponent => new(this, entity.GroupIndex, entity.Index);

        /// <inheritdoc cref="EntityHandle.Component{T}(WorldAccessor)"/>
        public SystemComponent<T> Component<T>(EntityHandle entity)
            where T : unmanaged, IEntityComponent => Component<T>(entity.ToIndex(ToNative()));

        /// <summary>
        /// The job completes at the next phase boundary, like one that Trecs scheduled. Declare
        /// what it reads and writes on the result, so later access waits for it.
        /// </summary>
        public SystemJobTracker TrackExternalJob(JobHandle handle)
        {
            var job = new PendingJob { Handle = handle };
            _data->Tracker.Track(job);
            return new SystemJobTracker(this, job);
        }

        internal void TrackGlobal<T>(in PendingJob job, bool isWrite)
            where T : unmanaged, IEntityComponent
        {
            int column = _data->GetAccessColumn(Index, GroupIndex.Null, TypeId<T>.Value, isWrite);
            ThrowIfFailed();
            TrecsAssert.That(
                column != ComponentTable.NoColumn,
                "The globals lack the component, or this system may not use it"
            );
            if (isWrite)
            {
                _data->Tracker.TrackWrite(job, column);
            }
            else
            {
                _data->Tracker.TrackRead(job, column);
            }
        }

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
    /// What <see cref="SystemWorld.TrackExternalJob"/> returns: declares the components of the
    /// job, as <see cref="ExternalJobTracker"/> does.
    /// </summary>
    // ponytail: globals only, add tag and group overloads when a struct system needs them.
    public readonly struct SystemJobTracker
    {
        readonly SystemWorld _world;
        readonly PendingJob _job;

        internal SystemJobTracker(SystemWorld world, PendingJob job)
        {
            _world = world;
            _job = job;
        }

        public SystemJobTracker ReadsGlobal<T>()
            where T : unmanaged, IEntityComponent
        {
            _world.TrackGlobal<T>(_job, isWrite: false);
            return this;
        }

        public SystemJobTracker WritesGlobal<T>()
            where T : unmanaged, IEntityComponent
        {
            _world.TrackGlobal<T>(_job, isWrite: true);
            return this;
        }
    }

    /// <summary>
    /// Like <see cref="ComponentAccessor{T}"/>, for Burst code on the main thread: waits for the
    /// jobs that use the component.
    /// </summary>
    public readonly struct SystemComponent<T>
        where T : unmanaged, IEntityComponent
    {
        readonly SystemWorld _world;

        // Null: the global entity's group.
        readonly GroupIndex _group;
        readonly int _index;

        internal SystemComponent(SystemWorld world, GroupIndex group, int index)
        {
            _world = world;
            _group = group;
            _index = index;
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
            int column = _world.Data.GetAccessColumn(
                _world.Index,
                _group,
                TypeId<T>.Value,
                isWrite
            );
            _world.ThrowIfFailed();

            // Only Burst code gets here after a failure, and has no value to go on with.
            TrecsAssert.That(
                column != ComponentTable.NoColumn,
                "The entity lacks the component, or this system may not use it"
            );
            return column;
        }

        ref T GetValue(int column)
        {
            ref var values = ref _world.Data.Table[column];
            TrecsAssert.That(
                (uint)_index < (uint)values.ReadableCount,
                "The entity index is past the end of its group"
            );
            return ref values.Values.Reinterpret<T>()[_index];
        }
    }
}
