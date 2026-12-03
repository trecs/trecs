using NUnit.Framework;
using Trecs.Internal;
using Unity.Jobs;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class RuntimeJobSchedulerGlobalReadTests
    {
        struct SlowJob : IJob
        {
            public void Execute() => System.Threading.Thread.Sleep(20);
        }

        [Test]
        public void GlobalReader_GatesWriters_ExceptExemptPairs()
        {
            using var scheduler = new RuntimeJobScheduler();
            var resource = ResourceId.Component<TestInt>();
            var copied = GroupIndex.FromIndex(0);
            var exempt = GroupIndex.FromIndex(1);
            scheduler.ExemptFromGlobalPresentationRead(resource, exempt);

            var reader = new SlowJob().Schedule();
            scheduler.TrackGlobalRead(reader);

            var deps = scheduler.IncludeWriteDep(default, resource, exempt);
            NAssert.IsTrue(deps.Equals(default(JobHandle)), "an exempt writer waits for nothing");
            NAssert.IsFalse(
                scheduler.SyncMainThread(resource, exempt),
                "an exempt write syncs nothing"
            );
            NAssert.IsTrue(scheduler.HasGlobalReader, "an exempt write completed the reader");

            deps = scheduler.IncludeWriteDep(default, resource, copied);
            NAssert.IsTrue(deps.Equals(reader), "a writer of a copied pair waits for the reader");
            NAssert.IsTrue(
                scheduler.SyncMainThread(resource, copied),
                "a write to a copied pair syncs"
            );
            NAssert.IsFalse(scheduler.HasGlobalReader, "the write left the reader outstanding");
            NAssert.IsTrue(reader.IsCompleted);

            scheduler.CompleteAllOutstanding();
        }
    }
}
