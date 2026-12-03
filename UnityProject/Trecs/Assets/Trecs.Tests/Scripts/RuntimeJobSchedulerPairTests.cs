using NUnit.Framework;
using Trecs.Internal;
using Unity.Jobs;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class RuntimeJobSchedulerPairTests
    {
        struct SlowJob : IJob
        {
            public void Execute() => System.Threading.Thread.Sleep(20);
        }

        [Test]
        public void Pair_OrdersWritersAndReaders_UntilThePhaseBoundary()
        {
            using var scheduler = new RuntimeJobScheduler();

            // Past the first row of groups: the row grows.
            var group = GroupIndex.FromIndex(300);

            foreach (
                var resource in new[]
                {
                    ResourceId.Component<TestInt>(),
                    ResourceId.Set(new SetId(12345)),
                }
            )
            {
                var writer = new SlowJob().Schedule();
                scheduler.TrackJobWrite(writer, resource, group);
                NAssert.IsTrue(
                    scheduler.IncludeReadDep(default, resource, group).Equals(writer),
                    "a reader waits for the writer"
                );

                var reader = new SlowJob().Schedule(writer);
                scheduler.TrackJobRead(reader, resource, group);
                scheduler.IncludeWriteDep(default, resource, group).Complete();
                NAssert.IsTrue(
                    writer.IsCompleted && reader.IsCompleted,
                    "a writer waits for the writer and the readers"
                );

                scheduler.CompleteAllOutstanding();
                NAssert.IsFalse(scheduler.HasOutstandingJobs);
                NAssert.IsTrue(
                    scheduler.IncludeWriteDep(default, resource, group).Equals(default(JobHandle)),
                    "a phase boundary left a job on the pair"
                );
            }
        }
    }
}
