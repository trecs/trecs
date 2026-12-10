using NUnit.Framework;
using Unity.Burst;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    // [BurstDiscard] code does not run in Burst, so a flag it clears stays set there.
    partial class BurstHelperSystem : ISystem
    {
        public int Result;
        public bool IsInBurst;

        public void Execute()
        {
            Add(World, 5, out Result, out int isInBurst);
            IsInBurst = isInBurst == 1;
        }

        [BurstCompile(CompileSynchronously = true)]
        static void Add(in WorldAccessor world, int amount, out int result, out int isInBurst)
        {
            bool flag = true;
            ClearInCSharp(ref flag);
            isInBurst = flag ? 1 : 0;
            world.GlobalComponent<TestGlobalInt>().Write.Value += amount;
            result = world.GlobalComponent<TestGlobalInt>().Read.Value;
        }

        [BurstDiscard]
        static void ClearInCSharp(ref bool flag) => flag = false;
    }

    [TestFixture]
    public class BurstHelperTests
    {
        [Test]
        public void StaticBurstCompileMethod_OfAClassSystem_RunsInBurst()
        {
            var system = new BurstHelperSystem();
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => builder.AddSystem(system),
                globalsTemplate: TestGlobalsTemplate.Template
            );

            env.StepFixedFrames(2);

            NAssert.AreEqual(10, system.Result);
            NAssert.IsTrue(system.IsInBurst, "[BurstCompile] method ran in C#");
        }
    }
}
