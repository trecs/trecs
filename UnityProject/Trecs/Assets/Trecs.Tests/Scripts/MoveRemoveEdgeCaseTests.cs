using System.Collections.Generic;
using NUnit.Framework;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    /// <summary>
    /// Tests for edge cases in move+remove interactions during entity submission.
    /// </summary>
    [TestFixture]
    public class MoveRemoveEdgeCaseTests
    {
        static readonly TagSet PartitionASet = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
        static readonly TagSet PartitionBSet = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

        #region QueueMoveOperation missing _entitiesRemoved check

        [Test]
        public void RemoveThenMove_SameEntity_EntityIsRemoved()
        {
            // QueueMoveOperation (main-thread) doesn't check _entitiesRemoved,
            // so a remove-then-move sequence could leave the move un-reverted.
            // The entity should be removed (remove supersedes move).
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var init = a.AddEntity(PartitionASet)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete();
            var handle = init.Handle;
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(TestTags.Gamma));

            // Remove first, then move — remove should win
            handle.ToIndex(a).Remove(a);
            handle.ToIndex(a).SetTag<TestPartitionB>(a);
            a.Submit();

            NAssert.AreEqual(
                0,
                a.CountEntitiesWithTags(TestTags.Gamma),
                "Entity should be removed — remove supersedes move"
            );
        }

        [Test]
        public void MoveThenRemove_SameEntity_EntityIsRemoved()
        {
            // Move-then-remove: QueueRemoveOperation calls RevertMoveOperationIfPreviouslyQueued,
            // so the move is reverted and the entity is removed. This should work.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var init = a.AddEntity(PartitionASet)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete();
            var handle = init.Handle;
            a.Submit();

            // Move first, then remove — remove should win
            handle.ToIndex(a).SetTag<TestPartitionB>(a);
            handle.ToIndex(a).Remove(a);
            a.Submit();

            NAssert.AreEqual(
                0,
                a.CountEntitiesWithTags(TestTags.Gamma),
                "Entity should be removed — remove reverts prior move"
            );
        }

        #endregion

        #region Move + remove in same group — swap-back invalidation

        [Test]
        public void MoveAndRemove_DifferentEntities_SameGroup_BothApplied()
        {
            // Entity A is moved out of group, entity B is removed from same group.
            // The move causes swap-back which could invalidate B's removal index.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                handles[i] = a.AddEntity(PartitionASet)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            NAssert.AreEqual(5, a.CountEntitiesWithTags(PartitionASet));

            // Move entity 1 to PartitionB, remove entity 4 (at the tail — will be swap-back source)
            handles[1].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[4].Remove(a);
            a.Submit();

            NAssert.AreEqual(
                3,
                a.CountEntitiesWithTags(PartitionASet),
                "PartitionA should have 3 entities (5 - 1 moved - 1 removed)"
            );
            NAssert.AreEqual(
                1,
                a.CountEntitiesWithTags(PartitionBSet),
                "PartitionB should have the 1 moved entity"
            );

            // Verify the moved entity has correct data
            var movedEntity = a.Query().WithTags(PartitionBSet).SingleHandle();
            NAssert.AreEqual(1, movedEntity.Component<TestInt>(a).Read.Value);

            // Verify removed entity no longer exists
            NAssert.IsFalse(handles[4].Exists(a));
        }

        [Test]
        public void MoveAndRemove_TailEntityMovedAndOtherRemoved_DataIntact()
        {
            // Move entity at the tail, remove entity in the middle.
            // The tail entity is the swap-back source for the removal.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                handles[i] = a.AddEntity(PartitionASet)
                    .Set(new TestInt { Value = i * 10 })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move tail entity (4) to PartitionB, remove middle entity (2)
            handles[4].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[2].Remove(a);
            a.Submit();

            NAssert.AreEqual(3, a.CountEntitiesWithTags(PartitionASet));
            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionBSet));

            // All surviving entities should still be accessible
            NAssert.IsTrue(handles[0].Exists(a));
            NAssert.IsTrue(handles[1].Exists(a));
            NAssert.IsFalse(handles[2].Exists(a)); // removed
            NAssert.IsTrue(handles[3].Exists(a));
            NAssert.IsTrue(handles[4].Exists(a)); // moved

            // Data should be intact
            NAssert.AreEqual(0, a.Component<TestInt>(handles[0]).Read.Value);
            NAssert.AreEqual(10, a.Component<TestInt>(handles[1]).Read.Value);
            NAssert.AreEqual(30, a.Component<TestInt>(handles[3]).Read.Value);
            NAssert.AreEqual(40, a.Component<TestInt>(handles[4]).Read.Value);
        }

        [Test]
        public void MoveAndRemove_MultipleMovesAndRemoves_SameGroup()
        {
            // Multiple entities moved and multiple removed from same group.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[10];
            for (int i = 0; i < 10; i++)
            {
                handles[i] = a.AddEntity(PartitionASet)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move entities 2, 5 to PartitionB. Remove entities 7, 8, 9 (tail entities).
            handles[2].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[5].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[7].Remove(a);
            handles[8].Remove(a);
            handles[9].Remove(a);
            a.Submit();

            NAssert.AreEqual(5, a.CountEntitiesWithTags(PartitionASet));
            NAssert.AreEqual(2, a.CountEntitiesWithTags(PartitionBSet));

            // Verify all surviving entities are accessible and have correct data
            for (int i = 0; i < 10; i++)
            {
                if (i == 7 || i == 8 || i == 9)
                {
                    NAssert.IsFalse(handles[i].Exists(a), $"Entity {i} should be removed");
                }
                else
                {
                    NAssert.IsTrue(handles[i].Exists(a), $"Entity {i} should still exist");
                    NAssert.AreEqual(
                        i,
                        a.Component<TestInt>(handles[i]).Read.Value,
                        $"Entity {i} data should be intact"
                    );
                }
            }
        }

        #endregion

        #region Cascading removes across submission iterations

        [Test]
        public void RemoveCallback_RemovesAnotherEntity_BothRemoved()
        {
            // When entity A is removed and its OnRemoved callback removes entity B,
            // both should be properly removed across submission iterations.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var handleA = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 1 })
                .AssertComplete()
                .Handle;
            var handleB = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 2 })
                .AssertComplete()
                .Handle;
            a.Submit();

            // Register callback: when any entity is removed, remove entity B
            var subscription = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnRemoved(
                    (group, indices) =>
                    {
                        if (handleB.Exists(a))
                        {
                            handleB.Remove(a);
                        }
                    }
                );

            handleA.Remove(a);
            a.Submit();

            NAssert.IsFalse(handleA.Exists(a), "Entity A should be removed");
            NAssert.IsFalse(handleB.Exists(a), "Entity B should be removed by callback");
            NAssert.AreEqual(0, a.CountEntitiesWithTags(TestTags.Alpha));

            subscription.Dispose();
        }

        [Test]
        public void RemoveCallback_SwapBackDoesNotCorruptSurvivors()
        {
            // Remove several entities. OnRemoved callback removes more.
            // Remaining entities should have correct data after all swap-backs.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var handles = new EntityHandle[8];
            for (int i = 0; i < 8; i++)
            {
                handles[i] = a.AddEntity(TestTags.Alpha)
                    .Set(new TestInt { Value = i * 100 })
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Callback: when entities are removed, also remove entity 6
            var subscription = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnRemoved(
                    (group, indices) =>
                    {
                        if (handles[6].Exists(a))
                        {
                            handles[6].Remove(a);
                        }
                    }
                );

            // Remove entities 0 and 3 directly
            handles[0].Remove(a);
            handles[3].Remove(a);
            a.Submit();

            // 0, 3, and 6 should be removed (6 by callback)
            NAssert.AreEqual(5, a.CountEntitiesWithTags(TestTags.Alpha));
            NAssert.IsFalse(handles[0].Exists(a));
            NAssert.IsFalse(handles[3].Exists(a));
            NAssert.IsFalse(handles[6].Exists(a));

            // Surviving entities should have correct data
            NAssert.AreEqual(100, a.Component<TestInt>(handles[1]).Read.Value);
            NAssert.AreEqual(200, a.Component<TestInt>(handles[2]).Read.Value);
            NAssert.AreEqual(400, a.Component<TestInt>(handles[4]).Read.Value);
            NAssert.AreEqual(500, a.Component<TestInt>(handles[5]).Read.Value);
            NAssert.AreEqual(700, a.Component<TestInt>(handles[7]).Read.Value);

            subscription.Dispose();
        }

        #endregion

        #region Dynamic component access during OnRemoved callbacks

        [Test]
        public void RemoveCallback_DynamicComponentAccess_ReadsRemovedEntityData()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var handle = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 42 })
                .AssertComplete()
                .Handle;
            a.Submit();

            int capturedValue = -1;

            var subscription = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnRemoved(
                    (group, indices) =>
                    {
                        for (int i = indices.Start; i < indices.End; i++)
                        {
                            var entityIndex = new EntityIndex(i, group);
                            capturedValue = entityIndex.Component<TestInt>(a).Read.Value;
                        }
                    }
                );

            handle.Remove(a);
            a.Submit();

            NAssert.AreEqual(42, capturedValue, "Should read TestInt from removed entity");
            NAssert.IsFalse(handle.Exists(a));

            subscription.Dispose();
        }

        [Test]
        public void RemoveCallback_DynamicComponentAccess_MultipleEntities()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var handles = new EntityHandle[4];
            for (int i = 0; i < 4; i++)
            {
                handles[i] = a.AddEntity(TestTags.Alpha)
                    .Set(new TestInt { Value = (i + 1) * 10 })
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            var capturedValues = new List<int>();

            var subscription = a
                .Events.EntitiesWithTags(TestTags.Alpha)
                .OnRemoved(
                    (group, indices) =>
                    {
                        for (int i = indices.Start; i < indices.End; i++)
                        {
                            var entityIndex = new EntityIndex(i, group);
                            capturedValues.Add(entityIndex.Component<TestInt>(a).Read.Value);
                        }
                    }
                );

            handles[1].Remove(a);
            handles[3].Remove(a);
            a.Submit();

            NAssert.AreEqual(2, capturedValues.Count);
            NAssert.That(capturedValues, Has.Member(20), "Should capture entity 1's value");
            NAssert.That(capturedValues, Has.Member(40), "Should capture entity 3's value");
            NAssert.AreEqual(2, a.CountEntitiesWithTags(TestTags.Alpha));

            subscription.Dispose();
        }

        #endregion
    }
}
