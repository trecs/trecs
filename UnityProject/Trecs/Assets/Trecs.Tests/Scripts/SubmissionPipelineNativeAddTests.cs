using NUnit.Framework;
using Unity.Collections;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    /// <summary>
    /// Tests for native add operations interacting with other structural changes
    /// in the submission pipeline.
    /// </summary>
    [TestFixture]
    public class SubmissionPipelineNativeAddTests
    {
        static readonly TagSet PartitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
        static readonly TagSet PartitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

        TestEnvironment CreateEnv()
        {
            return EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                TestTemplates.WithPartitions
            );
        }

        #region Native add + native remove in same frame

        [Test]
        public void NativeAdd_PlusNativeRemoveExisting_BothApplied()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var existing = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // Native add new entity + native remove existing
            using var refs = a.ReserveEntityHandles(1, Allocator.Temp);
            var init = nativeEcs.AddEntity(PartitionA, sortKey: 0, refs[0]);
            init.Set(new TestInt { Value = 99 });
            init.Set(new TestVec());
            nativeEcs.RemoveEntity(existing.ToIndex(a));
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionA));
            NAssert.IsFalse(existing.Exists(a));
        }

        [Test]
        public void NativeAdd_PlusNativeRemoveMultiple_CountCorrect()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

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

            // Remove 3 existing, add 2 new (native)
            nativeEcs.RemoveEntity(handles[0].ToIndex(a));
            nativeEcs.RemoveEntity(handles[2].ToIndex(a));
            nativeEcs.RemoveEntity(handles[4].ToIndex(a));

            using var refs = a.ReserveEntityHandles(2, Allocator.Temp);
            for (int i = 0; i < 2; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = 100 + i });
                init.Set(new TestVec());
            }
            a.Submit();

            // 5 - 3 + 2 = 4
            NAssert.AreEqual(4, a.CountEntitiesWithTags(PartitionA));
            NAssert.IsFalse(handles[0].Exists(a));
            NAssert.IsTrue(handles[1].Exists(a));
            NAssert.IsFalse(handles[2].Exists(a));
            NAssert.IsTrue(handles[3].Exists(a));
            NAssert.IsFalse(handles[4].Exists(a));
        }

        #endregion

        #region Native add + move in same frame

        [Test]
        public void NativeAdd_PlusMoveExisting_BothApplied()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 10 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;
            a.Submit();

            // Move existing to PartitionB + native add new to PartitionA
            handle.ToIndex(a).SetTag<TestPartitionB>(a);
            using var refs = a.ReserveEntityHandles(1, Allocator.Temp);
            var init = nativeEcs.AddEntity(PartitionA, sortKey: 0, refs[0]);
            init.Set(new TestInt { Value = 77 });
            init.Set(new TestVec());
            a.Submit();

            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionB));
            NAssert.AreEqual(10, a.Component<TestInt>(handle).Read.Value);
        }

        [Test]
        public void NativeAdd_PlusMoveAndRemove_AllApplied()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            var handles = new EntityHandle[4];
            for (int i = 0; i < 4; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i * 10 })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Move 0 to PartitionB, remove 1, native add 2 new
            handles[0].ToIndex(a).SetTag<TestPartitionB>(a);
            handles[1].Remove(a);
            using var refs = a.ReserveEntityHandles(2, Allocator.Temp);
            for (int i = 0; i < 2; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = 100 + i });
                init.Set(new TestVec());
            }
            a.Submit();

            // PartitionA: 2, 3 (original) + 100, 101 (new) = 4
            // PartitionB: 0 (moved) = 1
            NAssert.AreEqual(4, a.CountEntitiesWithTags(PartitionA));
            NAssert.AreEqual(1, a.CountEntitiesWithTags(PartitionB));
            NAssert.AreEqual(0, a.Component<TestInt>(handles[0]).Read.Value);
            NAssert.IsFalse(handles[1].Exists(a));
        }

        #endregion

        #region Deterministic ordering with reserved handles

        [Test]
        public void DeterministicAdd_ReverseSortKeys_OrderedCorrectly()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            const int count = 10;
            var refs = a.ReserveEntityHandles(count, Allocator.Temp);

            // Add in reverse order with sort keys 9,8,...,0
            for (int i = 0; i < count; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)(count - 1 - i), refs[i]);
                init.Set(new TestInt { Value = count - 1 - i });
                init.Set(new TestVec());
            }
            a.Submit();

            refs.Dispose();

            // Entities should be ordered by sort key (ascending)
            var group = a.WorldInfo.GetSingleGroupWithTags(PartitionA);
            for (int i = 0; i < count; i++)
            {
                var comp = a.Component<TestInt>(new EntityIndex(i, group));
                NAssert.AreEqual(
                    i,
                    comp.Read.Value,
                    $"Entity at index {i} should have value {i} (deterministic sort)"
                );
            }
        }

        [Test]
        public void DeterministicAdd_MixedManagedAndNative_ManagedFirst()
        {
            // Managed adds should appear before native adds in the final layout
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            // Managed add
            var managedHandle = a.AddEntity(PartitionA)
                .Set(new TestInt { Value = 1000 })
                .Set(new TestVec())
                .AssertComplete()
                .Handle;

            // Native adds
            var refs = a.ReserveEntityHandles(3, Allocator.Temp);
            for (int i = 0; i < 3; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = i });
                init.Set(new TestVec());
            }
            a.Submit();

            refs.Dispose();

            // Managed entity should be at index 0
            var group = a.WorldInfo.GetSingleGroupWithTags(PartitionA);
            NAssert.AreEqual(
                1000,
                a.Component<TestInt>(new EntityIndex(0, group)).Read.Value,
                "Managed add should be at index 0"
            );

            // Native adds should follow in sort-key order
            for (int i = 0; i < 3; i++)
            {
                NAssert.AreEqual(
                    i,
                    a.Component<TestInt>(new EntityIndex(1 + i, group)).Read.Value,
                    $"Native add with sort key {i} should be at index {1 + i}"
                );
            }
        }

        [Test]
        public void DeterministicAdd_PlusRemoveExisting_OrderStillCorrect()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            // Pre-existing entities
            var existing = new EntityHandle[3];
            for (int i = 0; i < 3; i++)
            {
                existing[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = -(i + 1) })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Remove entity 1, native add 5 new with sort keys
            existing[1].Remove(a);
            var refs = a.ReserveEntityHandles(5, Allocator.Temp);
            for (int i = 0; i < 5; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = i * 10 });
                init.Set(new TestVec());
            }
            a.Submit();

            refs.Dispose();

            // Should have 2 original + 5 new = 7
            NAssert.AreEqual(7, a.CountEntitiesWithTags(PartitionA));
            NAssert.IsFalse(existing[1].Exists(a));
            NAssert.IsTrue(existing[0].Exists(a));
            NAssert.IsTrue(existing[2].Exists(a));
        }

        #endregion

        #region Large-scale native adds

        [Test]
        public void LargeScale_NativeAdds_AllExistWithCorrectData()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            const int count = 200;
            var refs = a.ReserveEntityHandles(count, Allocator.Temp);

            for (int i = 0; i < count; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = i });
                init.Set(new TestVec());
            }
            a.Submit();

            NAssert.AreEqual(count, a.CountEntitiesWithTags(PartitionA));

            // Verify all entities accessible via reserved handles
            for (int i = 0; i < count; i++)
            {
                NAssert.IsTrue(refs[i].Exists(a), $"Entity {i} should exist");
                NAssert.AreEqual(
                    i,
                    a.Component<TestInt>(refs[i]).Read.Value,
                    $"Entity {i} data should be intact"
                );
            }

            refs.Dispose();
        }

        [Test]
        public void LargeScale_NativeAddsAndRemoves_Mixed()
        {
            using var env = CreateEnv();
            var a = env.Accessor;
            var nativeEcs = a.ToConcurrent();

            // First add 100 entities
            var handles = new EntityHandle[100];
            for (int i = 0; i < 100; i++)
            {
                handles[i] = a.AddEntity(PartitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            // Remove every 3rd, native add 50 new
            for (int i = 0; i < 100; i += 3)
                nativeEcs.RemoveEntity(handles[i].ToIndex(a));
            using var refs = a.ReserveEntityHandles(50, Allocator.Temp);
            for (int i = 0; i < 50; i++)
            {
                var init = nativeEcs.AddEntity(PartitionA, sortKey: (uint)i, refs[i]);
                init.Set(new TestInt { Value = 1000 + i });
                init.Set(new TestVec());
            }
            a.Submit();

            int removedCount = (100 + 2) / 3; // 34
            NAssert.AreEqual(100 - removedCount + 50, a.CountEntitiesWithTags(PartitionA));
        }

        #endregion
    }
}
