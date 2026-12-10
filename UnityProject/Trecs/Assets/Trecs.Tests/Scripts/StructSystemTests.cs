using NUnit.Framework;
using Trecs.Collections;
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
            public ComponentWrite<TestGlobalInt> Total;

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

    public struct AlphaSet : IEntitySet<TestAlpha> { }

    // Draws once from the fixed stream, fills a set, asks which groups a query matches, then
    // pauses itself, system 0.
    [RunInBurst]
    partial struct WorldStateStructSystem : ISystem
    {
        public void Execute()
        {
            World.FixedRng.NextUint();
            var set = World.Set<AlphaSet>().Write;
            GroupIndex group = default;
            foreach (var entity in World.Query().WithTags<TestAlpha>().Indices())
            {
                group = entity.GroupIndex;
                if (World.Component<TestInt>(entity).Read.Value % 2 == 1)
                    set.Add(entity);
            }

            int inSet = World.Query().WithTags<TestAlpha>().InSet<AlphaSet>().Count();
            int read = World.Set<AlphaSet>().Read.Count;
            int matches = World.Query().WithTags<TestAlpha>().Matches(group) ? 1 : 0;
            int notMatches = World.Query().WithoutTags<TestAlpha>().Matches(group) ? 1 : 0;
            var groups = World.Query().WithTags<TestAlpha>().Groups();
            int groupMatch = groups.Count == 1 && groups[0] == group ? 1 : 0;
            int iterated = 0;
            foreach (var g in groups)
                if (g == group)
                    iterated++;
            World.GlobalComponent<TestGlobalInt>().Write.Value =
                iterated * 100000
                + groupMatch * 10000
                + inSet * 1000
                + read * 100
                + matches * 10
                + notMatches;
            World.SetSystemPaused(0, true);
        }
    }

    [RunInBurst]
    partial struct RemoveByTagStructSystem : ISystem
    {
        public void Execute() => World.RemoveEntitiesWithTags<TestAlpha>();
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
        public void Execute_ThatFails_ThrowsFromBurst()
        {
            using var env = CreateEnvironment(new FailingStructSystem());

            // From Burst an InvalidOperationException, from C# a TrecsException.
            NAssert.Catch(() => env.StepFixedFrames(1));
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

        [Test]
        public void WorldState_InBurst_Rng_Sets_GroupMatch_Pause()
        {
            using var env = CreateEnvironment(new WorldStateStructSystem(), seed: 7);
            NAssert.IsInstanceOf<WorldStateStructSystem>(env.Accessor.GetSystems()[0].System);
            AddAlphas(env, 3);

            env.StepFixedFrames(2);

            // The world forks VariableRng from it. Paused after the first frame, so the system drew once.
            var expected = new Rng(7);
            expected.Fork();
            expected.NextUint();
            NAssert.AreEqual(expected.GetState(), env.Accessor.FixedRng.GetState());
            NAssert.AreEqual(112210, env.Accessor.GlobalComponent<TestGlobalInt>().Read.Value);
            NAssert.IsTrue(env.Accessor.IsSystemPaused(0));
        }

        [Test]
        public void RemoveEntitiesWithTags_InBurst_RemovesAll()
        {
            using var env = CreateEnvironment(new RemoveByTagStructSystem());
            AddAlphas(env, 3);

            env.StepFixedFrames(1);
            env.Accessor.Submit();

            NAssert.AreEqual(0, env.Accessor.CountEntitiesWithTags<TestAlpha>());
        }

        static void AddAlphas(TestEnvironment env, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                env.Accessor.AddEntity(TestTags.Alpha)
                    .Set(new TestInt { Value = i })
                    .AssertComplete();
            }
            env.Accessor.Submit();
        }

        static TestEnvironment CreateEnvironment(ISystem system, ulong? seed = null) =>
            EcsTestHelper.CreateEnvironment(
                new WorldSettings { RandomSeed = seed },
                builder => builder.AddSystem(system).AddSet<AlphaSet>(),
                globalsTemplate: TestGlobalsTemplate.Template,
                TestTemplates.SimpleAlpha
            );
    }
}
