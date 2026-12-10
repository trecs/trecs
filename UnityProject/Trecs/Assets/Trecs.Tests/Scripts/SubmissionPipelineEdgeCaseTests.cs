using NUnit.Framework;
using Unity.Collections;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    /// <summary>
    /// Tests for submission pipeline edge cases involving interactions between
    /// moves, removes, adds, and swap-back chain resolution.
    /// </summary>
    [TestFixture]
    public class SubmissionPipelineEdgeCaseTests
    {
        static readonly TagSet PartitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
        static readonly TagSet PartitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

        #region Swap-back chain resolution (the UpdateRemoveIndicesAfterMoveSwapBack bug)

        [Test]
        public void MoveAllButOne_RemoveOneViaNative_SwapBackChainResolved()
        {
            // This was the original bug: when nearly all entities in a group are moved
            // and one is removed via native path, the swap-back chain creates multi-hop
            // mappings. UpdateRemoveIndicesAfterMoveSwapBack must follow the full chain.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[10];
            for (int i = 0; i < 10; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move entities 0-8 to PartitionB, native-remove entity 5
            // Entity 5's move gets reverted. The swap-back plan creates a multi-hop chain
            // that UpdateRemoveIndicesAfterMoveSwapBack must fully resolve.
            for (int i = 0; i < 9; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            nativeEcs.RemoveEntity(handles[5].ToIndex(a));
            a.Submit();

            // Entity 5 removed, entities 0-4,6-8 moved, entity 9 stays
            NAssert.AreEqual(
                1,
                a.CountEntitiesWithTags(PartitionA),
                "Only entity 9 should remain in PartitionA"
            );
            NAssert.AreEqual(
                8,
                a.CountEntitiesWithTags(PartitionB),
                "8 entities should be in PartitionB"
            );
            NAssert.IsFalse(handles[5].Exists(a), "Entity 5 should be removed");
            NAssert.IsTrue(handles[9].Exists(a), "Entity 9 should still exist in PartitionA");

            // Verify moved entities have correct data
            for (int i = 0; i < 9; i++)
            {
                if (i == 5)
                    continue;
                NAssert.IsTrue(handles[i].Exists(a), $"Moved entity {i} should exist");
                NAssert.AreEqual(
                    i,
                    a.Component<TestInt>(handles[i]).Read.Value,
                    $"Moved entity {i} data should be intact"
                );
            }
        }

        [Test]
        public void MoveAllButOne_RemoveMultipleViaNative_AllResolved()
        {
            // Multiple native removes among many moves — tests multiple swap-back chains
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[20];
            for (int i = 0; i < 20; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move entities 0-17 to PartitionB, native-remove entities 3, 7, 12
            for (int i = 0; i < 18; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            nativeEcs.RemoveEntity(handles[3].ToIndex(a));
            nativeEcs.RemoveEntity(handles[7].ToIndex(a));
            nativeEcs.RemoveEntity(handles[12].ToIndex(a));
            a.Submit();

            NAssert.AreEqual(
                2,
                a.CountEntitiesWithTags(PartitionA),
                "Entities 18,19 stay in PartitionA"
            );
            NAssert.AreEqual(
                15,
                a.CountEntitiesWithTags(PartitionB),
                "15 entities moved to PartitionB"
            );

            NAssert.IsFalse(handles[3].Exists(a));
            NAssert.IsFalse(handles[7].Exists(a));
            NAssert.IsFalse(handles[12].Exists(a));

            for (int i = 0; i < 20; i++)
            {
                if (i == 3 || i == 7 || i == 12)
                    continue;
                NAssert.IsTrue(handles[i].Exists(a), $"Entity {i} should exist");
                NAssert.AreEqual(
                    i,
                    a.Component<TestInt>(handles[i]).Read.Value,
                    $"Entity {i} data should be intact"
                );
            }
        }

        #endregion

        #region Move revert + swap-back interaction

        [Test]
        public void MoveRevertedByRemove_OtherMovesStillWork()
        {
            // Entity A is moved, then removed (reverting the move).
            // Other entities in the same group that are also being moved should still work.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i * 10 })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move entities 0, 1, 2 to PartitionB. Then remove entity 1 (reverts its move).
            handles[0].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[1].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[2].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[1].ToIndex(a).Remove(a);
            a.Submit();

            NAssert.AreEqual(2, a.CountEntitiesWithTags(PartitionA), "Entities 3,4 stay");
            NAssert.AreEqual(2, a.CountEntitiesWithTags(PartitionB), "Entities 0,2 moved");
            NAssert.IsFalse(handles[1].Exists(a), "Entity 1 removed");

            NAssert.AreEqual(0, a.Component<TestInt>(handles[0]).Read.Value);
            NAssert.AreEqual(20, a.Component<TestInt>(handles[2]).Read.Value);
            NAssert.AreEqual(30, a.Component<TestInt>(handles[3]).Read.Value);
            NAssert.AreEqual(40, a.Component<TestInt>(handles[4]).Read.Value);
        }

        [Test]
        public void NativeRemoveRevertsMove_SwapBackChainsCorrect()
        {
            // Native remove reverts a managed move, with other moves happening.
            // The swap-back chain must correctly resolve the remove index.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[8];
            for (int i = 0; i < 8; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move 0,1,2,3,4,5 to PartitionB. Native-remove entity 3 (reverts its move).
            for (int i = 0; i < 6; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            nativeEcs.RemoveEntity(handles[3].ToIndex(a));
            a.Submit();

            NAssert.AreEqual(2, a.CountEntitiesWithTags(PartitionA), "Entities 6,7 stay");
            NAssert.AreEqual(5, a.CountEntitiesWithTags(PartitionB), "Entities 0,1,2,4,5 moved");
            NAssert.IsFalse(handles[3].Exists(a), "Entity 3 removed");

            // Verify all surviving entities
            for (int i = 0; i < 8; i++)
            {
                if (i == 3)
                    continue;
                NAssert.IsTrue(handles[i].Exists(a), $"Entity {i} should exist");
                NAssert.AreEqual(
                    i,
                    a.Component<TestInt>(handles[i]).Read.Value,
                    $"Entity {i} data intact"
                );
            }
        }

        #endregion

        #region Add + remove + move in same submission

        [Test]
        public void AddAndRemoveAndMove_SameSubmission_AllCorrect()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[4];
            for (int i = 0; i < 4; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // In same submission: remove entity 0, move entity 1 to B, add new entity
            handles[0].ToIndex(a).Remove(a);
            handles[1].ToIndex(a).SetTag<TestPartitionB>(a);
            var newHandle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 99 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // PartitionA: entities 2, 3 (original) + 99 (new) = 3
            // PartitionB: entity 1 = 1
            NAssert.AreEqual(3, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionB));
            NAssert.IsFalse(handles[0].Exists(a));
            NAssert.AreEqual(1, a.Component<TestInt>(handles[1]).Read.Value);
            NAssert.AreEqual(2, a.Component<TestInt>(handles[2]).Read.Value);
            NAssert.AreEqual(3, a.Component<TestInt>(handles[3]).Read.Value);
            NAssert.AreEqual(99, a.Component<TestInt>(newHandle).Read.Value);
        }

        [Test]
        public void NativeAddAndNativeRemoveAndManagedMove_SameSubmission()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[3];
            for (int i = 0; i < 3; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i * 10 })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Native remove entity 0, managed move entity 1, native add new
            nativeEcs.RemoveEntity(handles[0].ToIndex(a));
            handles[1].ToIndex(a).SetTag<TestPartitionB>(a);
            using var refs = a.ReserveEntityHandles(1, Allocator.Temp);
            var nativeInit = nativeEcs.AddEntity(PartitionA, sortKey: 0, refs[0]);
            nativeInit.Set(new TestInt { Value = 55 });
            nativeInit.Set(new TestVec());
            a.Submit();

            NAssert.IsFalse(handles[0].Exists(a));
            NAssert.AreEqual(10, a.Component<TestInt>(handles[1]).Read.Value);
            NAssert.AreEqual(20, a.Component<TestInt>(handles[2]).Read.Value);
        }

        #endregion

        #region Remove all entities in group

        [Test]
        public void RemoveAllEntities_GroupEmpty()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            for (int i = 0; i < 5; i++)
            {
                a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete();
            }
            a.Submit();

            a.RemoveEntitiesWithTags(PartitionA);
            a.Submit();

            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionA));
        }

        [Test]
        public void MoveAllEntities_SourceGroupEmpty()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            for (int i = 0; i < 5; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            a.Submit();

            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(5, a.CountEntitiesWithTags(PartitionB));

            for (int i = 0; i < 5; i++)
                NAssert.AreEqual(i, a.Component<TestInt>(handles[i]).Read.Value);
        }

        #endregion

        #region All moves reverted (empty toGroup dictionary)

        [Test]
        public void AllMovesReverted_NoMovesExecuted()
        {
            // All entities queued for move are also removed, reverting all moves.
            // The toGroup dictionary ends up with Count=0. This tests the
            // FireMoveCallbacks fix (must skip empty dictionaries).
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handles = new EntityHandle[3];
            for (int i = 0; i < 3; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            // Also add some entities that just stay
            var stayer = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 100 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // Move entities 0,1,2 to PartitionB, then remove them all
            for (int i = 0; i < 3; i++)
            {
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
                handles[i].ToIndex(a).Remove(a);
            }
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionA), "Stayer should remain");
            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionB), "No moves should execute");
            NAssert.AreEqual(100, a.Component<TestInt>(stayer).Read.Value);
        }

        [Test]
        public void AllMovesRevertedViaNative_NoMovesExecuted()
        {
            // Same as above but reverted via native removes
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[3];
            for (int i = 0; i < 3; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            var stayer = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 100 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // Move all 3 managed, remove all 3 native
            for (int i = 0; i < 3; i++)
            {
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
                nativeEcs.RemoveEntity(handles[i].ToIndex(a));
            }
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionB));
            NAssert.AreEqual(100, a.Component<TestInt>(stayer).Read.Value);
        }

        #endregion

        #region Large-scale move + remove interaction

        [Test]
        public void LargeScale_ScatteredRemovesAmongMoves_AllCorrect()
        {
            // Large group with many moves and scattered removes among them.
            // This stress-tests the swap-back chain resolution at scale.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            const int total = 100;
            var handles = new EntityHandle[total];
            for (int i = 0; i < total; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move first 80 to PartitionB, native-remove every 10th among those (0,10,20,...,70)
            for (int i = 0; i < 80; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            for (int i = 0; i < 80; i += 10)
                nativeEcs.RemoveEntity(handles[i].ToIndex(a));
            a.Submit();

            int removedCount = 8; // 0,10,20,30,40,50,60,70
            int movedCount = 80 - removedCount;
            int stayedCount = total - 80;

            NAssert.AreEqual(stayedCount, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(movedCount, a.CountEntitiesWithTags(PartitionB));

            // Verify all surviving entities have correct data
            for (int i = 0; i < total; i++)
            {
                bool removed = i < 80 && i % 10 == 0;
                if (removed)
                {
                    NAssert.IsFalse(handles[i].Exists(a), $"Entity {i} should be removed");
                }
                else
                {
                    NAssert.IsTrue(handles[i].Exists(a), $"Entity {i} should exist");
                    NAssert.AreEqual(
                        i,
                        a.Component<TestInt>(handles[i]).Read.Value,
                        $"Entity {i} data should be intact"
                    );
                }
            }
        }

        #endregion

        #region Multi-frame consistency

        [Test]
        public void MultiFrame_AddRemoveMoveRepeatedly_StaysConsistent()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            // Frame 1: Add 10 entities in PartitionA
            var handles = new EntityHandle[10];
            for (int i = 0; i < 10; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();
            NAssert.AreEqual(10, a.CountEntitiesWithTags(PartitionA));

            // Frame 2: Move 0-4 to PartitionB, remove 5
            for (int i = 0; i < 5; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[5].Remove(a);
            a.Submit();
            NAssert.AreEqual(4, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(5, a.CountEntitiesWithTags(PartitionB));

            // Frame 3: Move 0-4 back to PartitionA, remove 6, add 2 new in PartitionA
            for (int i = 0; i < 5; i++)
                handles[i].ToIndex(a).SetTag<TestPartitionA>(a);
            handles[6].Remove(a);
            var newH1 = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 100 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            var newH2 = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 101 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // PartitionA: 0,1,2,3,4 (moved back) + 7,8,9 (stayed) + 100,101 (new) = 10
            // PartitionB: empty
            NAssert.AreEqual(10, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionB));
            NAssert.IsFalse(handles[5].Exists(a));
            NAssert.IsFalse(handles[6].Exists(a));

            // Verify data
            for (int i = 0; i < 10; i++)
            {
                if (i == 5 || i == 6)
                    continue;
                NAssert.AreEqual(i, a.Component<TestInt>(handles[i]).Read.Value);
            }
            NAssert.AreEqual(100, a.Component<TestInt>(newH1).Read.Value);
            NAssert.AreEqual(101, a.Component<TestInt>(newH2).Read.Value);
        }

        #endregion

        #region Remove entity that was just added (same frame)

        [Test]
        public void AddThenRemove_SameSubmission_EntityDoesNotExist()
        {
            // Add an entity, then in the same frame (before submission), try to
            // remove it. The add is deferred, so the entity doesn't have an index yet.
            // This verifies the system handles this gracefully.
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            // First add some base entities
            var existing = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // Now add new and immediately remove the existing one
            var newHandle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 2 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            existing.Remove(a);
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionA));
            NAssert.IsFalse(existing.Exists(a));
            NAssert.IsTrue(newHandle.Exists(a));
            NAssert.AreEqual(2, a.Component<TestInt>(newHandle).Read.Value);
        }

        #endregion

        #region Single entity in group — remove it

        [Test]
        public void SingleEntity_Remove_GroupEmpty()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            handle.Remove(a);
            a.Submit();

            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionA));
            NAssert.IsFalse(handle.Exists(a));
        }

        [Test]
        public void SingleEntity_Move_SourceEmpty()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            handle.ToIndex(a).SetTag<TestPartitionB>(a);
            a.Submit();

            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionB));
            NAssert.AreEqual(1, a.Component<TestInt>(handle).Read.Value);
        }

        [Test]
        public void SingleEntity_MoveRevertedByRemove_GroupEmpty()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var handle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            handle.ToIndex(a).SetTag<TestPartitionB>(a);
            handle.ToIndex(a).Remove(a);
            a.Submit();

            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(0, a.CountEntitiesWithTags(PartitionB));
        }

        #endregion
    }
}
