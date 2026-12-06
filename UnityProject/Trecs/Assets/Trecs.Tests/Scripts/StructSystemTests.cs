using NUnit.Framework;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [RunInBurst]
    partial struct CountingStructSystem : ISystem
    {
        // Between ticks only a copy of the system lives on.
        int _tickCount;

        partial struct AddJob
        {
            public int Amount;

            [ForEachEntity(typeof(TestAlpha))]
            readonly void Execute(ref TestInt value) => value.Value += Amount;
        }

        partial struct DoubleJob
        {
            [ForEachEntity]
            readonly void Execute(ref TestInt value) => value.Value *= 2;
        }

        partial struct SumJob
        {
            [FromGlobalEntity]
            public NativeComponentWrite<TestGlobalInt> Total;

            [ForEachEntity(typeof(TestAlpha))]
            readonly void Execute(in TestInt value) => Total.Value.Value += value.Value;
        }

        public void Execute()
        {
            _tickCount++;
            var alphas = World.Query().WithTags<TestAlpha>();

            new AddJob { Amount = _tickCount }.ScheduleParallel(World);
            new DoubleJob().ScheduleParallel(alphas);
            World.GlobalComponent<TestGlobalInt>().Write.Value = 1000 * alphas.Count();
            new SumJob().Run(World);
        }
    }

    [RunInBurst]
    partial struct EntityOpsStructSystem : ISystem
    {
        public void Execute()
        {
            int sum = 0;
            int lacking = 0;
            foreach (var entity in World.Query().WithTags<TestAlpha>().Handles())
            {
                if (!entity.Exists(World) || !entity.TryComponent<TestInt>(World, out var value))
                    continue;

                sum += value.Read.Value;
                if (value.Read.Value == 2)
                    entity.Remove(World);
                if (!entity.TryComponent<TestGlobalInt>(World, out _))
                    lacking++;
            }

            World.GlobalComponent<TestGlobalInt>().Write.Value = sum * 100 + lacking;
        }
    }

    partial struct TestNotInTemplate : IEntityComponent { }

    [RunInBurst]
    partial struct FailingStructSystem : ISystem
    {
        public void Execute() => _ = World.GlobalComponent<TestNotInTemplate>().Read;
    }

    [TestFixture]
    public class StructSystemTests
    {
        [Test]
        public void Execute_SchedulesAndRunsJobs_AndKeepsItsState()
        {
            using var env = CreateEnvironment(new CountingStructSystem());
            for (int i = 1; i <= 3; i++)
            {
                env.Accessor.AddEntity(TestTags.Alpha)
                    .Set(new TestInt { Value = i })
                    .AssertComplete();
            }

            env.Accessor.Submit();
            env.StepFixedFrames(2);

            // ((i + 1) * 2 + 2) * 2
            NAssert.AreEqual(
                3000 + 12 + 16 + 20,
                env.Accessor.GlobalComponent<TestGlobalInt>().Read.Value
            );
        }

        [Test]
        public void Execute_ThatFails_ThrowsInCSharp()
        {
            using var env = CreateEnvironment(new FailingStructSystem());

            NAssert.Throws<TrecsException>(() => env.StepFixedFrames(1));
        }

        [Test]
        public void EntityOps_InBurst_ReadOtherEntities_AndRemove()
        {
            using var env = CreateEnvironment(new EntityOpsStructSystem());
            for (int i = 1; i <= 3; i++)
            {
                env.Accessor.AddEntity(TestTags.Alpha)
                    .Set(new TestInt { Value = i })
                    .AssertComplete();
            }
            env.Accessor.Submit();

            env.StepFixedFrames(1);

            NAssert.AreEqual(603, env.Accessor.GlobalComponent<TestGlobalInt>().Read.Value);
            NAssert.AreEqual(2, env.Accessor.CountEntitiesWithTags<TestAlpha>());
        }

        static TestEnvironment CreateEnvironment(ISystem system) =>
            EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => builder.AddSystem(system),
                globalsTemplate: TestGlobalsTemplate.Template,
                TestTemplates.SimpleAlpha
            );
    }
}
