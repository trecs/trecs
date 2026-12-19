using System;
using System.ComponentModel;
using System.Diagnostics;
using Trecs.Internal;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace Trecs
{
    /// <summary>
    /// A registration of an entity callback. Burst code can make and end one. Without
    /// <see cref="Dispose"/>, it lasts as long as the world.
    /// </summary>
    public readonly struct EntityCallbackSubscription
    {
        internal readonly int Record;
        internal readonly int Version;

        internal EntityCallbackSubscription(int record, int version)
        {
            Record = record;
            Version = version;
        }

        /// <summary>A second call does nothing.</summary>
        public void Dispose(WorldAccessor world) => world.RemoveCallback(this);
    }
}

namespace Trecs.Internal
{
    [Flags]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public enum EntityCallbackEvents
    {
        Added = 1,
        Removed = 2,
        Moved = 4,
    }

    /// <summary>The events of the world without entities.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public enum WorldEvent
    {
        SubmissionStarted,
        SubmissionCompleted,
        DeserializeStarted,
        DeserializeCompleted,
        FixedUpdateStarted,
        FixedUpdateCompleted,
        VariableUpdateStarted,
        VariableUpdateCompleted,
        InputsApplied,
        Shutdown,
    }

    /// <summary>Runs an entity callback over entities of one group. For source-generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public delegate void EntityCallbackRun(in JobData callback, int start, int end);

    /// <summary>
    /// Source generation adds this to the struct of an entity callback that runs in Burst. The job
    /// producer is there only so that Unity calls <see cref="EntityCallbacks.EarlyJobInit{T}"/> at
    /// load: Burst code can then register the callback.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [JobProducerType(typeof(EntityCallbacks.Producer<>))]
    public interface IEntityCallback : IPlannedFields
    {
        EntityCallbackRun GetRun();
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    internal static class EntityCallbacks
    {
        /// <inheritdoc cref="WorldJobs.EarlyJobInit"/>
        [BurstDiscard]
        public static void EarlyJobInit<T>()
            where T : struct, IEntityCallback
        {
            if (!JobType<T>.IsRegistered)
            {
                JobType<T>.RegisterCallback(default(T).GetRun());
            }
        }

        // A callback is never scheduled: the world calls its Run.
        internal struct Producer<T>
            where T : struct, IEntityCallback
        {
            // Kept for Burst AOT entry-point scan; UnityLinker strips it otherwise.
            [Preserve]
            public static void Execute(
                ref T job,
                IntPtr additionalData,
                IntPtr bufferRangePatchData,
                ref JobRanges ranges,
                int jobIndex
            ) { }
        }
    }

    internal unsafe struct EntityCallbackRecord
    {
        // Bumped at each use of the slot, so a subscription of an earlier use finds nothing.
        public int Version;
        public byte IsLive;

        // A World.Events observer in EventsManager, by record index. Else a callback of JobType,
        // or a system's event hook.
        public byte IsManaged;

        // Hook of the system that World belongs to.
        public byte IsSystemHook;
        public int Hook;

        // A World.Events observer: the world warns when one is left at dispose.
        public byte WarnsAtDispose;

        // The accessor that registered it, among the scheduler's worlds.
        public int World;
        public int JobType;
        public int Plan;

        // The callback struct, with its pass-through arguments.
        public void* Data;
        public int Size;
    }

    internal struct EntityCallbackEntry
    {
        public int Priority;
        public int Record;

        // The group's position among the groups of the plan's query.
        public int Ordinal;
    }

    /// <summary>
    /// The event callbacks of a world: one list for each channel, sorted by priority. Equal
    /// priorities keep the order of registration. A channel is a world event, or an entity event
    /// of one group. Burst code adds and removes; C# calls them.
    /// </summary>
    internal unsafe struct EntityCallbackRegistry : IDisposable
    {
        readonly AllocatorManager.AllocatorHandle _allocator;

        public UnsafeList<EntityCallbackRecord> Records;
        UnsafeList<int> _freeRecords;

        // The world events, then Added, Removed and Moved of each group: see Channel.
        UnsafeList<UnsafeList<EntityCallbackEntry>> _channels;

        // The channels that callers walk now: nothing is added to them.
        UnsafeList<int> _invoking;

        // Removed during a call, since the caller walks the lists: their entries stay, so the
        // slots are reused only once the entries are gone.
        UnsafeList<int> _deadRecords;

        public EntityCallbackRegistry(AllocatorManager.AllocatorHandle allocator)
        {
            _allocator = allocator;
            Records = new(64, allocator);
            _freeRecords = new(16, allocator);
            _channels = new(WorldEventCount, allocator);
            _invoking = new(4, allocator);
            _deadRecords = new(4, allocator);
        }

        public void Dispose()
        {
            for (int i = 0; i < Records.Length; i++)
            {
                Free(ref Records.ElementAt(i));
            }

            Records.Dispose();
            _freeRecords.Dispose();
            for (int i = 0; i < _channels.Length; i++)
            {
                _channels.ElementAt(i).Dispose();
            }

            _channels.Dispose();
            _invoking.Dispose();
            _deadRecords.Dispose();
        }

        const int WorldEventCount = (int)WorldEvent.Shutdown + 1;
        const int EntityEventCount = 3;

        // Rounds up: the last group may lack its later channels.
        public readonly int GroupCount =>
            (math.max(0, _channels.Length - WorldEventCount) + EntityEventCount - 1)
            / EntityEventCount;

        public static int Channel(WorldEvent worldEvent) => (int)worldEvent;

        /// <param name="entityEvent">One event, not a combination.</param>
        public static int Channel(EntityCallbackEvents entityEvent, GroupIndex group)
        {
            int kind = entityEvent switch
            {
                EntityCallbackEvents.Added => 0,
                EntityCallbackEvents.Removed => 1,
                _ => 2,
            };
            return WorldEventCount + group.Index * EntityEventCount + kind;
        }

        public EntityCallbackSubscription AddRecord(in EntityCallbackRecord record)
        {
            int index;
            if (_freeRecords.Length > 0)
            {
                index = _freeRecords[_freeRecords.Length - 1];
                _freeRecords.RemoveAt(_freeRecords.Length - 1);
            }
            else
            {
                index = Records.Length;
                Records.Add(default);
            }

            ref var slot = ref Records.ElementAt(index);
            int version = slot.Version + 1;
            slot = record;
            slot.Version = version;
            slot.IsLive = 1;
            return new EntityCallbackSubscription(index, version);
        }

        public void AddEntry(
            EntityCallbackEvents events,
            GroupIndex group,
            int ordinal,
            int priority,
            int record
        )
        {
            for (int bit = 1; bit <= (int)EntityCallbackEvents.Moved; bit <<= 1)
            {
                if (((int)events & bit) != 0)
                {
                    AddEntry(Channel((EntityCallbackEvents)bit, group), ordinal, priority, record);
                }
            }
        }

        public void AddEntry(int channel, int ordinal, int priority, int record)
        {
            CheckNotInvoking(channel);
            while (_channels.Length <= channel)
            {
                _channels.Add(new UnsafeList<EntityCallbackEntry>(0, _allocator));
            }

            Insert(
                ref _channels.ElementAt(channel),
                new EntityCallbackEntry
                {
                    Priority = priority,
                    Record = record,
                    Ordinal = ordinal,
                }
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckNotInvoking(int channel)
        {
            if (_invoking.Contains(channel))
                throw new InvalidOperationException(
                    $"Cannot register a callback for event channel {channel} during that event"
                );
        }

        /// <returns>False: it ended already.</returns>
        public bool Remove(in EntityCallbackSubscription subscription)
        {
            if ((uint)subscription.Record >= (uint)Records.Length)
            {
                return false;
            }

            ref var record = ref Records.ElementAt(subscription.Record);
            if (record.IsLive == 0 || record.Version != subscription.Version)
            {
                return false;
            }

            Free(ref record);
            _deadRecords.Add(subscription.Record);
            if (_invoking.Length == 0)
            {
                RemoveDeadEntries();
            }

            return true;
        }

        /// <summary>The list stays the same until <see cref="EndInvoke"/>: nothing is added to the channel.</summary>
        public UnsafeList<EntityCallbackEntry> BeginInvoke(int channel)
        {
            _invoking.Add(channel);
            return channel < _channels.Length ? _channels[channel] : default;
        }

        public void EndInvoke()
        {
            _invoking.RemoveAt(_invoking.Length - 1);
            if (_invoking.Length == 0 && _deadRecords.Length > 0)
            {
                RemoveDeadEntries();
            }
        }

        public readonly bool HasEntries(int channel) =>
            channel < _channels.Length && _channels[channel].Length > 0;

        public readonly bool HasRemoved(GroupIndex group)
        {
            int channel = Channel(EntityCallbackEvents.Removed, group);
            return channel < _channels.Length && _channels[channel].Length > 0;
        }

        void RemoveDeadEntries()
        {
            for (int c = 0; c < _channels.Length; c++)
            {
                ref var list = ref _channels.ElementAt(c);
                int kept = 0;
                for (int i = 0; i < list.Length; i++)
                {
                    var entry = list[i];
                    if (Records[entry.Record].IsLive != 0)
                    {
                        list[kept++] = entry;
                    }
                }

                list.Length = kept;
            }

            _freeRecords.AddRange(_deadRecords);
            _deadRecords.Clear();
        }

        static void Insert(ref UnsafeList<EntityCallbackEntry> list, in EntityCallbackEntry entry)
        {
            int index = list.Length;
            while (index > 0 && list[index - 1].Priority > entry.Priority)
            {
                index--;
            }

            list.InsertRange(index, 1);
            list[index] = entry;
        }

        static void Free(ref EntityCallbackRecord record)
        {
            if (record.Data != null)
            {
                UnsafeUtility.Free(record.Data, Allocator.Persistent);
            }

            record.Data = null;
            record.IsLive = 0;
        }
    }
}
