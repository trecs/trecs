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
        /// <param name="plan">Over the same groups.</param>
        /// <param name="run">Calls the Burst function of the callback.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityEventsSubscription RegisterCallback<T>(
            this WorldAccessor world,
            ReadOnlyList<GroupIndex> groups,
            int priority,
            EntityCallbackEvents events,
            T callback,
            JobPlanHandle plan,
            EntityCallbackRun run
        )
            where T : unmanaged
        {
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
                    plan.FillCallback(world, data, planGroups[group.Index]);
                    run(data, range.Start, range.End);
                }
            );
        }
    }
}
