using NUnit.Framework;
using Trecs.Internal;
using Unity.Jobs;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class RuntimeJobSchedulerCombineTests
    {
        struct SlowJob : IJob
        {
            public void Execute() => System.Threading.Thread.Sleep(20);
        }

        [Test]
        public void Dependencies_HoldEachHandleOnce_AndDependOnEveryHandle()
        {
            using var scheduler = new RuntimeJobScheduler();
            ref var tracker = ref scheduler.Tracker;
            var resource = ResourceId.Component<TestInt>();
            var first = new SlowJob().Schedule();
            var second = new SlowJob().Schedule();
            var third = new SlowJob().Schedule();
            for (int g = 0; g < 4; g++)
            {
                var job =
                    g < 2 ? first
                    : g == 2 ? second
                    : third;
                scheduler.TrackJobWrite(job, resource, GroupIndex.FromIndex(g));
            }

            int GetSlot(int group) =>
                scheduler.Tracker.GetSlot(resource.Value, GroupIndex.FromIndex(group));

            tracker.BeginDependencies(default);
            tracker.IncludeRead(GetSlot(0));
            tracker.IncludeRead(GetSlot(1));
            NAssert.IsTrue(
                tracker.CombineDependencies().Equals(first),
                "one handle, named twice, needs no combine"
            );

            int sharedCount = tracker.EndSharedDependencies();
            tracker.BeginOwnDependencies(sharedCount);
            tracker.IncludeRead(GetSlot(2));
            var both = tracker.CombineDependencies();
            NAssert.IsFalse(both.Equals(first), "a second handle needs a combine");

            tracker.BeginOwnDependencies(sharedCount);
            tracker.IncludeRead(GetSlot(0));
            NAssert.IsTrue(
                tracker.CombineDependencies().Equals(first),
                "a job kept what another one waits for"
            );

            // Zero shared dependencies + one own dependency needs no combine.
            tracker.BeginDependencies(default);
            int emptyShared = tracker.EndSharedDependencies();
            NAssert.AreEqual(0, emptyShared);
            tracker.BeginOwnDependencies(emptyShared);
            tracker.IncludeRead(GetSlot(2));
            NAssert.IsTrue(
                tracker.CombineDependencies().Equals(second),
                "one own handle with no shared deps needs no combine"
            );

            both.Complete();
            NAssert.IsTrue(first.IsCompleted && second.IsCompleted, "the combine lost a handle");
            scheduler.CompleteAllOutstanding();
        }
    }
}
