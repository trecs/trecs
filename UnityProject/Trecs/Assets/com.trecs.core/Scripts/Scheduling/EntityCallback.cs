using System;
using System.ComponentModel;
using Trecs.Collections;

namespace Trecs.Internal
{
    [Flags]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public enum EntityCallbackEvents
    {
        Added = 1,
        Removed = 2,
    }

    /// <summary>Runs an entity callback over entities of one group. For source-generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public delegate void EntityCallbackRun(in JobData callback, int start, int end);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class EntityCallbackExtensions
    {
        /// <summary>A callback in C#.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityEventsSubscription RegisterCallback(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups,
            int priority,
            EntityCallbackEvents events,
            EntitiesAddedObserver callback
        )
        {
            var subscription = world.Events.EntitiesInGroups(groups).WithPriority(priority);
            if ((events & EntityCallbackEvents.Added) != 0)
            {
                subscription.OnAdded(callback);
            }

            if ((events & EntityCallbackEvents.Removed) != 0)
            {
                subscription.OnRemoved(callback.Invoke);
            }

            world.KeepForWorld(subscription);
            return subscription;
        }

        /// <summary>A callback in Burst.</summary>
        /// <param name="run">Calls the Burst function of the callback.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityEventsSubscription RegisterCallback<T>(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups,
            int priority,
            EntityCallbackEvents events,
            T callback,
            EntityCallbackRun run
        )
            where T : unmanaged, IPlannedFields
        {
            var scheduler = world.JobScheduler;
            int plan = MakePlan<T>(world, scheduler.Data.AddQuery(groups));
            var planGroups = new int[world.WorldInfo.AllGroups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                planGroups[groups[i].Index] = i;
            }

            // ponytail: two transitions to Burst per callback and group. None once submission itself
            // runs in Burst and calls them from a native list.
            return world.RegisterCallback(
                groups,
                priority,
                events,
                (group, range) =>
                {
                    var filled = callback;
                    var data = JobData.Of(ref filled);
                    // Jobs run only at world dispose: a submission completes them first.
                    if (scheduler.HasOutstandingJobs)
                    {
                        scheduler.CompleteAllOutstanding();
                    }

                    var systemWorld = world.UpdateSystemWorld();
                    JobPlanScheduler.FillCallback(
                        ref scheduler.Data,
                        plan,
                        data,
                        planGroups[group.Index]
                    );
                    systemWorld.ThrowIfFailed();
                    run(data, range.Start, range.End);
                }
            );
        }

        static int MakePlan<T>(WorldAccessor world, int query)
            where T : unmanaged, IPlannedFields
        {
            var builder = new JobPlanBuilder(world, typeof(T).Name, query, tags: default);
            JobType<T>.AddFields(builder);
            return builder.BuildCallback();
        }
    }
}
