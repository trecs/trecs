using NUnit.Framework;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [TestFixture]
    public class WorldDisposeTests
    {
        [Test]
        public void World_Dispose_AfterMixedOperations_DoesNotThrow()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.WithPartitions);
            var a = env.Accessor;

            var partitionA = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionA);
            var partitionB = TagSet.FromTags(TestTags.Gamma, TestTags.PartitionB);

            // Add entities
            var refs = new EntityHandle[5];
            for (int i = 0; i < 5; i++)
            {
                var init = a.AddEntity(partitionA)
                    .Set(new TestInt { Value = i })
                    .Set(new TestVec { X = i, Y = i })
                    .AssertComplete();
                refs[i] = init.Handle;
            }
            a.Submit();

            // Remove some
            refs[0].Remove(a);
            refs[2].Remove(a);
            a.Submit();

            // Move some
            refs[1].ToIndex(a).SetTag<TestPartitionB>(a);
            a.Submit();

            // Add more
            a.AddEntity(partitionA).Set(new TestInt { Value = 99 }).AssertComplete();
            a.Submit();

            // Dispose should not throw
            NAssert.DoesNotThrow(() => env.Dispose());
        }

        [Test]
        public void World_IsDisposed_TrueAfterDispose()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var world = env.World;

            NAssert.IsFalse(world.IsDisposed);

            env.Dispose();

            NAssert.IsTrue(world.IsDisposed);
        }
    }
}
