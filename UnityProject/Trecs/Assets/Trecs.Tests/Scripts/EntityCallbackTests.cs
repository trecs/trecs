using NUnit.Framework;
using Unity.Collections;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    [RunInBurst]
    partial class CallbackCountingSystem : ISystem
    {
        public int Added;

        [OnAdded]
        [ForEachEntity(typeof(TestAlpha))]
        void OnAlphaAdded(in TestInt _) => Added++;

        [OnAdded]
        [ForEachEntity(typeof(TestAlpha))]
        static void AddToGlobal(in TestInt value, [FromGlobalEntity] ref TestGlobalInt total) =>
            total.Value += value.Value;

        public void Execute() { }
    }

    [TestFixture]
    public partial class EntityCallbackTests
    {
        [OnAdded(AutoRegister = false)]
        [ForEachEntity(typeof(TestAlpha))]
        static void OnAdded(
            in TestInt value,
            [PassThroughArgument] NativeList<int> values,
            [PassThroughArgument] bool isDoubled
        )
        {
            values.Add(isDoubled ? value.Value * 2 : value.Value);
        }

        [OnRemoved(AutoRegister = false)]
        [ForEachEntity(typeof(TestAlpha))]
        static void OnRemoved(
            EntityHandle self,
            in TestInt value,
            in NativeWorldAccessor world,
            [PassThroughArgument] NativeList<int> values,
            [PassThroughArgument] NativeReference<int> resolvedCount
        )
        {
            values.Add(value.Value);
            resolvedCount.Value += self.Exists(world) ? 1 : 0;
        }

        [Test]
        public void Added_GetsEachEntityOnce_UntilUnregistered()
        {
            using var values = new NativeList<int>(Allocator.Persistent);
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var subscription = RegisterOnAdded(env.Accessor, values, isDoubled: true);

            AddAlphas(env.Accessor, 3);
            subscription.Dispose();
            AddAlphas(env.Accessor, 1);

            NAssert.AreEqual(new[] { 2, 4, 6 }, values.AsArray().ToArray());
        }

        [Test]
        public void Removed_ReadsTheRemovedRows_AndHandlesDoNotResolve()
        {
            // Before the world: its disposal removes the other entities.
            using var values = new NativeList<int>(Allocator.Persistent);
            using var resolvedCount = new NativeReference<int>(Allocator.Persistent);
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            RegisterOnRemoved(env.Accessor, values, resolvedCount);
            AddAlphas(env.Accessor, 5);

            var group = env.Accessor.WorldInfo.GetSingleGroupWithTags(TestTags.Alpha);
            env.Accessor.RemoveEntity(new EntityIndex(0, group));
            env.Accessor.RemoveEntity(new EntityIndex(2, group));
            env.Accessor.Submit();

            values.Sort();
            NAssert.AreEqual(new[] { 1, 3 }, values.AsArray().ToArray());
            NAssert.AreEqual(0, resolvedCount.Value);
        }

        [Test]
        public void CallbacksOfASystem_RegisterOnTheirOwn()
        {
            var system = new CallbackCountingSystem();
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => builder.AddSystem(system),
                globalsTemplate: TestGlobalsTemplate.Template,
                TestTemplates.SimpleAlpha
            );

            AddAlphas(env.Accessor, 3);

            NAssert.AreEqual(3, system.Added);
            NAssert.AreEqual(6, env.Accessor.GlobalComponent<TestGlobalInt>().Read.Value);
        }

        static void AddAlphas(WorldAccessor accessor, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                accessor.AddEntity(TestTags.Alpha).Set(new TestInt { Value = i }).AssertComplete();
            }

            accessor.Submit();
        }
    }
}
