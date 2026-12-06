using System;
using System.Collections.Generic;
using System.ComponentModel;
using Trecs.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class EventsManager : IDisposable
    {
        readonly TrecsLog _log;
        readonly RuntimeJobScheduler _scheduler;

        // By record of the scheduler's event callbacks. Null: the record is a callback of a JobType.
        // Else an EntitiesAddedObserver (adds, removes), an EntitiesMovedObserver or an Action
        // (world events).
        readonly List<Delegate> _observers = new();
        readonly List<string> _debugNames = new();

        public EventsManager(TrecsLog log, RuntimeJobScheduler scheduler)
        {
            _log = log;
            _scheduler = scheduler;
        }

        ref EntityCallbackRegistry Callbacks => ref _scheduler.Data.Callbacks;

        internal IDisposable ObserveEntitiesAddedEvent(
            GroupIndex group,
            EntitiesAddedObserver observer,
            int priority = 0,
            string debugName = null
        ) => Observe(group, EntityCallbackEvents.Added, observer, priority, debugName);

        internal IDisposable ObserveEntitiesRemovedEvent(
            GroupIndex group,
            EntitiesRemovedObserver observer,
            int priority = 0,
            string debugName = null
        ) =>
            Observe(
                group,
                EntityCallbackEvents.Removed,
                new EntitiesAddedObserver(observer),
                priority,
                debugName
            );

        internal IDisposable ObserveEntitiesMovedEvent(
            GroupIndex toGroup,
            EntitiesMovedObserver observer,
            int priority = 0,
            string debugName = null
        ) => Observe(toGroup, EntityCallbackEvents.Moved, observer, priority, debugName);

        internal IDisposable ObserveWorldEvent(
            WorldEvent worldEvent,
            Action observer,
            int priority,
            string debugName
        )
        {
            var subscription = AddWorldObserver(
                worldEvent,
                priority,
                observer,
                debugName,
                warnsAtDispose: true
            );
            return new ActionDisposable(() => Callbacks.Remove(subscription));
        }

        IDisposable Observe(
            GroupIndex group,
            EntityCallbackEvents entityEvent,
            Delegate observer,
            int priority,
            string debugName
        )
        {
            var subscription = AddObserver(
                new ReadOnlyList<GroupIndex>(new List<GroupIndex> { group }),
                entityEvent,
                priority,
                observer,
                debugName,
                warnsAtDispose: true
            );
            return new ActionDisposable(() => Callbacks.Remove(subscription));
        }

        /// <summary>A C# observer, in the same order as callbacks that run in Burst.</summary>
        internal EntityCallbackSubscription AddObserver(
            ReadOnlyList<GroupIndex> groups,
            EntityCallbackEvents events,
            int priority,
            Delegate observer,
            string debugName,
            bool warnsAtDispose
        )
        {
            var subscription = AddRecord(observer, debugName, warnsAtDispose);
            for (int i = 0; i < groups.Count; i++)
            {
                Callbacks.AddEntry(events, groups[i], i, priority, subscription.Record);
            }

            return subscription;
        }

        /// <summary>A C# observer of a world event. A system's event hooks are ones too.</summary>
        internal EntityCallbackSubscription AddWorldObserver(
            WorldEvent worldEvent,
            int priority,
            Action observer,
            string debugName,
            bool warnsAtDispose
        )
        {
            var subscription = AddRecord(observer, debugName, warnsAtDispose);
            Callbacks.AddEntry(
                EntityCallbackRegistry.Channel(worldEvent),
                0,
                priority,
                subscription.Record
            );
            return subscription;
        }

        EntityCallbackSubscription AddRecord(
            Delegate observer,
            string debugName,
            bool warnsAtDispose
        )
        {
            var subscription = Callbacks.AddRecord(
                new EntityCallbackRecord
                {
                    IsManaged = 1,
                    WarnsAtDispose = (byte)(warnsAtDispose ? 1 : 0),
                }
            );
            while (_observers.Count <= subscription.Record)
            {
                _observers.Add(null);
                _debugNames.Add(null);
            }

            _observers[subscription.Record] = observer;
            _debugNames[subscription.Record] = debugName;
            return subscription;
        }

        internal void InvokeAdded(GroupIndex group, EntityRange range) =>
            Invoke(
                EntityCallbackRegistry.Channel(EntityCallbackEvents.Added, group),
                group,
                default,
                range
            );

        internal void InvokeRemoved(GroupIndex group, EntityRange range) =>
            Invoke(
                EntityCallbackRegistry.Channel(EntityCallbackEvents.Removed, group),
                group,
                default,
                range
            );

        internal void InvokeMoved(GroupIndex fromGroup, GroupIndex toGroup, EntityRange range) =>
            Invoke(
                EntityCallbackRegistry.Channel(EntityCallbackEvents.Moved, toGroup),
                toGroup,
                fromGroup,
                range
            );

        internal void InvokeWorld(WorldEvent worldEvent) =>
            Invoke(EntityCallbackRegistry.Channel(worldEvent), default, default, default);

        internal bool HasObservers(WorldEvent worldEvent) =>
            Callbacks.HasEntries(EntityCallbackRegistry.Channel(worldEvent));

        internal bool HasRemovedCallbacks(GroupIndex group) => Callbacks.HasRemoved(group);

        internal int CallbackGroupCount => Callbacks.GroupCount;

        internal void NotifyOnSubmissionStarted() => InvokeWorld(WorldEvent.SubmissionStarted);

        internal void NotifyOnSubmissionCompleted() => InvokeWorld(WorldEvent.SubmissionCompleted);

        void Invoke(int channel, GroupIndex group, GroupIndex fromGroup, EntityRange range)
        {
            var entries = Callbacks.BeginInvoke(channel);
            List<Exception> exceptions = null;
            try
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var entry = entries[i];
                    var record = Callbacks.Records[entry.Record];
                    if (record.IsLive == 0)
                    {
                        continue;
                    }

                    try
                    {
                        if (record.IsSystemHook != 0)
                        {
                            _scheduler
                                .Calls.GetWorld(record.World)
                                .System.OnWorldEvent(record.Hook);
                        }
                        else if (record.IsManaged == 0)
                        {
                            InvokeInBurst(record, entry.Ordinal, range);
                        }
                        else
                        {
                            switch (_observers[entry.Record])
                            {
                                case EntitiesAddedObserver observer:
                                    observer(group, range);
                                    break;
                                case EntitiesMovedObserver observer:
                                    observer(fromGroup, group, range);
                                    break;
                                case Action observer:
                                    observer();
                                    break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        exceptions ??= new List<Exception>();
                        exceptions.Add(ex);
                    }
                }
            }
            finally
            {
                Callbacks.EndInvoke();
            }

            ObserverExceptionHelper.Rethrow(exceptions);
        }

        // ponytail: two transitions to Burst per callback and group. Measured: about 60 µs per
        // submit for all of Delve's callbacks (Release editor), against about 1 ms in their bodies
        // for 500 soldiers.
        unsafe void InvokeInBurst(in EntityCallbackRecord record, int ordinal, EntityRange range)
        {
            // Jobs run only at world dispose: a submission completes them first.
            if (_scheduler.HasOutstandingJobs)
            {
                _scheduler.CompleteAllOutstanding();
            }

            var world = _scheduler.Calls.GetWorld(record.World).UpdateSystemWorld();

            // The plan fills the fields of a copy: the record keeps the pass-through arguments.
            byte* copy = stackalloc byte[record.Size];
            UnsafeUtility.MemCpy(copy, record.Data, record.Size);
            var data = JobData.Of(copy);
            JobPlanScheduler.FillCallback(ref _scheduler.Data, record.Plan, data, ordinal);
            world.ThrowIfFailed();
            JobType.Get(record.JobType).Run(data, range.Start, range.End);
        }

        public EntityEventsBuilder Events(
            WorldInfo worldInfo,
            WorldAccessor world,
            SystemRunner systemRunner
        )
        {
            return new EntityEventsBuilder(this, worldInfo, world, systemRunner);
        }

        public void Dispose()
        {
            if (_log.IsWarningEnabled())
            {
                var records = Callbacks.Records;
                for (int i = 0; i < records.Length; i++)
                {
                    if (records[i].IsLive != 0 && records[i].WarnsAtDispose != 0)
                    {
                        _log.Warning(
                            "World event observer {0} not cleaned up by accessor {1}",
                            _observers[i]?.Method.Name,
                            _debugNames[i] ?? "<unknown>"
                        );
                    }
                }
            }

            _observers.Clear();
            _debugNames.Clear();
        }
    }
}
