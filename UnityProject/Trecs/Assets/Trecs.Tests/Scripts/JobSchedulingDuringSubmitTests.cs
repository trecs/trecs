using System;
using NUnit.Framework;
using Trecs.Internal;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class JobSchedulingDuringSubmitTests
    {
        [Test]
        public void TrackJob_DuringOnAddedCallback_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            var sub = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnAdded(
                    (GroupIndex group, EntityRange indices) =>
                    {
                        scheduler.TrackJob(default);
                    }
                );

            a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.Throws<InvalidOperationException>(() => a.Submit());
            sub.Dispose();
        }

        [Test]
        public void TrackJob_DuringOnRemovedCallback_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();

            var sub = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnRemoved(
                    (GroupIndex group, EntityRange indices) =>
                    {
                        scheduler.TrackJob(default);
                    }
                );

            var group = a.WorldInfo.GetSingleGroupWithTags(TestTags.Alpha);
            (new EntityIndex(0, group)).Remove(a);

            NAssert.Throws<InvalidOperationException>(() => a.Submit());
            sub.Dispose();
        }

        [Test]
        public void TrackJob_DuringOnMovedCallback_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            var partitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
            var partitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

            a.AddEntity(partitionA).AssertComplete();
            a.Submit();

            var sub = a
                .Events.EntitiesWithTags(partitionB)
                .OnMoved(
                    (GroupIndex fromGroup, GroupIndex toGroup, EntityRange indices) =>
                    {
                        scheduler.TrackJob(default);
                    }
                );

            var groupA = a.WorldInfo.GetSingleGroupWithTags(partitionA);
            (new EntityIndex(0, groupA)).SetTag<TestPartitionB>(a);

            NAssert.Throws<InvalidOperationException>(() => a.Submit());
            sub.Dispose();
        }

        [Test]
        public void TrackJobRead_DuringCallback_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            var sub = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnAdded(
                    (GroupIndex group, EntityRange indices) =>
                    {
                        scheduler.TrackJobRead(default, ResourceId.Component<TestInt>(), group);
                    }
                );

            a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.Throws<InvalidOperationException>(() => a.Submit());
            sub.Dispose();
        }

        [Test]
        public void TrackJobWrite_DuringCallback_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            var sub = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnAdded(
                    (GroupIndex group, EntityRange indices) =>
                    {
                        scheduler.TrackJobWrite(default, ResourceId.Component<TestInt>(), group);
                    }
                );

            a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.Throws<InvalidOperationException>(() => a.Submit());
            sub.Dispose();
        }

        [Test]
        public void TrackJob_OutsideSubmission_DoesNotThrow()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            NAssert.DoesNotThrow(() => scheduler.TrackJob(default));

            scheduler.CompleteAllOutstanding();
        }

        [Test]
        public void TrackJob_DuringOnSubmissionCompleted_DoesNotThrow()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            var scheduler = env.World.GetSystemRunner().JobScheduler;

            bool callbackFired = false;
            var sub = a.Events.OnSubmissionCompleted(() =>
            {
                scheduler.TrackJob(default);
                callbackFired = true;
            });

            a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.DoesNotThrow(() => a.Submit());
            NAssert.IsTrue(callbackFired);

            scheduler.CompleteAllOutstanding();
            sub.Dispose();
        }
    }
}
