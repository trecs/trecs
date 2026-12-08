using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class EntityHandleTests
    {
        #region Basics

        [Test]
        public void EntityHandle_Default_IsNull()
        {
            var entityHandle = default(EntityHandle);
            NAssert.IsTrue(entityHandle.IsNull);
        }

        [Test]
        public void EntityHandle_Created_IsNotNull()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;

            NAssert.IsFalse(entityHandle.IsNull);
        }

        [Test]
        public void EntityHandle_Equality_SameEntity()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle1 = init.Handle;
            var entityHandle2 = init.Handle;

            NAssert.IsTrue(entityHandle1.Equals(entityHandle2));
        }

        [Test]
        public void EntityHandle_Equality_DifferentEntity()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init1 = a.AddEntity(TestTags.Alpha).AssertComplete();
            var init2 = a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.IsFalse(init1.Handle.Equals(init2.Handle));
        }

        #endregion

        #region Conversion

        [Test]
        public void EntityHandle_ToIndex_Valid()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            var entityIndex = entityHandle.ToIndex(a);
            var group = a.WorldInfo.GetSingleGroupWithTags(TestTags.Alpha);

            NAssert.AreEqual(group, entityIndex.GroupIndex);
        }

        [Test]
        public void EntityHandle_Exists_AfterSubmit_True()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            NAssert.IsTrue(entityHandle.Exists(a));
        }

        [Test]
        public void EntityHandle_Exists_AfterRemove_False()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            entityHandle.Remove(a);
            a.Submit();

            NAssert.IsFalse(entityHandle.Exists(a));
        }

        #endregion

        #region Stability

        [Test]
        public void EntityHandle_StableAfterOtherAdded()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).Set(new TestInt { Value = 11 }).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            // Add another entity
            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();

            NAssert.IsTrue(entityHandle.Exists(a));
            var comp = a.Component<TestInt>(entityHandle);
            NAssert.AreEqual(11, comp.Read.Value);
        }

        [Test]
        public void EntityHandle_StableAfterOtherRemoved()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init1 = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 11 })
                .AssertComplete();
            var entityHandle1 = init1.Handle;

            var init2 = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 22 })
                .AssertComplete();
            var entityHandle2 = init2.Handle;

            a.AddEntity(TestTags.Alpha).Set(new TestInt { Value = 33 }).AssertComplete();
            a.Submit();

            // Remove the second entity
            entityHandle2.Remove(a);
            a.Submit();

            // First entity should still be valid
            NAssert.IsTrue(entityHandle1.Exists(a));
            var comp = a.Component<TestInt>(entityHandle1);
            NAssert.AreEqual(11, comp.Read.Value);
        }

        [Test]
        public void EntityHandle_StableAfterMove()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var partitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
            var partitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

            var init = a.AddEntity(partitionA).Set(new TestInt { Value = 42 }).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            var entityIndex = entityHandle.ToIndex(a);
            entityIndex.SetTag<TestPartitionB>(a);
            a.Submit();

            NAssert.IsTrue(entityHandle.Exists(a));
            var comp = a.Component<TestInt>(entityHandle);
            NAssert.AreEqual(42, comp.Read.Value);
        }

        [Test]
        public void EntityHandle_ToIndex_AfterOtherRemoved_StillValid()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            // Add three entities
            var init0 = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 100 })
                .AssertComplete();

            var init1 = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 200 })
                .AssertComplete();

            var init2 = a.AddEntity(TestTags.Alpha)
                .Set(new TestInt { Value = 300 })
                .AssertComplete();

            a.Submit();

            var entityHandle0 = init0.Handle;
            var entityHandle2 = init2.Handle;

            // Remove the middle entity (triggers swap-back)
            init1.Handle.Remove(a);
            a.Submit();

            // Both remaining entity refs should still resolve to valid entity indices
            NAssert.IsTrue(entityHandle0.Exists(a));
            NAssert.IsTrue(entityHandle2.Exists(a));

            var comp0 = a.Component<TestInt>(entityHandle0);
            var comp2 = a.Component<TestInt>(entityHandle2);
            NAssert.AreEqual(100, comp0.Read.Value);
            NAssert.AreEqual(300, comp2.Read.Value);
        }

        [Test]
        public void EntityHandle_ToIndex_AfterMultipleStructuralCycles()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var partitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
            var partitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

            // Create tracked entity
            var init = a.AddEntity(partitionA)
                .Set(new TestInt { Value = 77 })
                .Set(new TestVec { X = 1.0f, Y = 2.0f })
                .AssertComplete();
            var trackedRef = init.Handle;
            a.Submit();

            // Round 1: add 5 entities, remove 2
            var roundRefs = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                var r = a.AddEntity(partitionA).Set(new TestInt { Value = i }).AssertComplete();
                roundRefs[i] = r.Handle;
            }
            a.Submit();
            roundRefs[0].Remove(a);
            roundRefs[2].Remove(a);
            a.Submit();

            // Round 2: move tracked entity to PartitionB, add 3 more, remove 1
            trackedRef.ToIndex(a).SetTag<TestPartitionB>(a);
            var round2Refs = new EntityHandle[3];
            for (int i = 0; i < 3; i++)
            {
                var r = a.AddEntity(partitionA)
                    .Set(new TestInt { Value = 100 + i })
                    .AssertComplete();
                round2Refs[i] = r.Handle;
            }
            a.Submit();
            round2Refs[1].Remove(a);
            a.Submit();

            // Round 3: add 5 more to PartitionA
            for (int i = 0; i < 5; i++)
            {
                a.AddEntity(partitionA).Set(new TestInt { Value = 200 + i }).AssertComplete();
            }
            a.Submit();

            // Verify tracked entity ref still resolves correctly
            NAssert.IsTrue(trackedRef.Exists(a), "Tracked entity should still exist");
            var entityIndex = trackedRef.ToIndex(a);
            var intComp = a.Component<TestInt>(entityIndex);
            var vecComp = a.Component<TestVec>(entityIndex);
            NAssert.AreEqual(77, intComp.Read.Value);
            NAssert.AreEqual(1.0f, vecComp.Read.X, 0.001f);
            NAssert.AreEqual(2.0f, vecComp.Read.Y, 0.001f);
        }

        [Test]
        public void EntityHandle_MultipleConversions_Consistent()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;
            a.Submit();

            var entityIndex1 = entityHandle.ToIndex(a);
            var entityIndex2 = entityHandle.ToIndex(a);

            NAssert.AreEqual(entityIndex1, entityIndex2);
        }

        #endregion

        #region Ordering

        [Test]
        public void EntityHandle_CompareTo_OrdersByIdThenVersion()
        {
            var a = new EntityHandle(1, 5);
            var b = new EntityHandle(1, 6);
            var c = new EntityHandle(2, 0);

            NAssert.Less(a.CompareTo(b), 0);
            NAssert.Less(b.CompareTo(c), 0);
            NAssert.Greater(c.CompareTo(a), 0);
        }

        [Test]
        public void EntityHandle_CompareTo_EqualHandles_IsZero()
        {
            var a = new EntityHandle(3, 7);
            var b = new EntityHandle(3, 7);

            NAssert.AreEqual(0, a.CompareTo(b));
        }

        [Test]
        public void EntityHandle_CompareTo_NullSortsFirst()
        {
            NAssert.Less(EntityHandle.Null.CompareTo(new EntityHandle(1, 0)), 0);
        }

        [Test]
        public void EntityHandle_UsableAsMultiHashMapUniqueKey()
        {
            using var map = new NativeParallelMultiHashMap<EntityHandle, int>(8, Allocator.Temp);

            var first = new EntityHandle(1, 0);
            var second = new EntityHandle(2, 0);
            map.Add(first, 10);
            map.Add(first, 11);
            map.Add(second, 20);

            var (keys, uniqueCount) = map.GetUniqueKeyArray(Allocator.Temp);
            using (keys)
            {
                NAssert.AreEqual(2, uniqueCount);
                NAssert.AreEqual(first, keys[0]);
                NAssert.AreEqual(second, keys[1]);
            }
        }

        #endregion

        #region Hash Determinism

        [Test]
        public void EntityHandle_GetHashCode_SameForSameRef()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init = a.AddEntity(TestTags.Alpha).AssertComplete();
            var entityHandle = init.Handle;

            NAssert.AreEqual(entityHandle.GetHashCode(), entityHandle.GetHashCode());
        }

        [Test]
        public void EntityHandle_GetHashCode_DifferentForDifferentRefs()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            var init1 = a.AddEntity(TestTags.Alpha).AssertComplete();
            var init2 = a.AddEntity(TestTags.Alpha).AssertComplete();

            NAssert.AreNotEqual(init1.Handle.GetHashCode(), init2.Handle.GetHashCode());
        }

        [Test]
        public void EntityHandle_GetHashCode_DeterministicAcrossWorlds()
        {
            int HashForFirstEntity()
            {
                using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
                var init = env.Accessor.AddEntity(TestTags.Alpha).AssertComplete();
                return init.Handle.GetHashCode();
            }

            var hash1 = HashForFirstEntity();
            var hash2 = HashForFirstEntity();

            NAssert.AreEqual(
                hash1,
                hash2,
                "First entity ref hash should be deterministic across world instances"
            );
        }

        [Test]
        public void EntityRange_GetHashCode_IsDeterministic()
        {
            var range = new EntityRange(42, 100);

            // math.hash(new int2(42, 100)) is the deterministic hash used by
            // EntityHandle and EntityIndex. EntityRange should use the same approach.
            int expected = unchecked((int)math.hash(new int2(42, 100)));

            NAssert.AreEqual(
                expected,
                range.GetHashCode(),
                "EntityRange.GetHashCode should use deterministic math.hash, not HashCode.Combine"
            );
        }

        [Test]
        public void EntityRange_GetHashCode_DifferentForDifferentRanges()
        {
            var range1 = new EntityRange(0, 10);
            var range2 = new EntityRange(0, 11);
            var range3 = new EntityRange(1, 10);

            NAssert.AreNotEqual(range1.GetHashCode(), range2.GetHashCode());
            NAssert.AreNotEqual(range1.GetHashCode(), range3.GetHashCode());
        }

        #endregion
    }
}
