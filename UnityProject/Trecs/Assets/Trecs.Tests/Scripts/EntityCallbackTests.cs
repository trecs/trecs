using System;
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

    // Registers in Burst, and ends the registration in Burst at its first tick.
    [RunInBurst]
    partial struct BurstRegisteringSystem : ISystem
    {
        readonly NativeList<int> _values;
        EntityCallbackSubscription _subscription;

        public BurstRegisteringSystem(NativeList<int> values)
            : this() => _values = values;

        [OnAdded(AutoRegister = false)]
        [ForEachEntity(typeof(TestAlpha))]
        static void Record(in TestInt value, [PassThroughArgument] NativeList<int> values) =>
            values.Add(value.Value);

        public void OnReady() => _subscription = RegisterRecord(World, _values);

        public void Execute() => _subscription.Dispose(World);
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
            subscription.Dispose(env.Accessor);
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
        public void WorldDispose_FiresRemovedObserversOfEveryGroup()
        {
            int removed = 0;
            var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var observer = env
                .Accessor.Events.EntitiesWithTags<TestAlpha>()
                .OnRemoved((_, range) => removed += range.Count);
            IDisposable shutdown = null;
            shutdown = env.Accessor.Events.OnShutdown(() =>
            {
                observer.Dispose();
                shutdown.Dispose();
            });
            AddAlphas(env.Accessor, 2);

            env.Dispose();

            NAssert.AreEqual(2, removed);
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

        [Test]
        public void ABurstRegistration_RunsBetweenObserversByPriority_UntilBurstEndsIt()
        {
            using var values = new NativeList<int>(Allocator.Persistent);
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => builder.AddSystem(new BurstRegisteringSystem(values)),
                TestTemplates.SimpleAlpha
            );
            var alphas = env.Accessor.Events.EntitiesWithTags<TestAlpha>();
            using var before = alphas.WithPriority(-1).OnAdded((_, _) => values.Add(-100));
            using var after = env
                .Accessor.Events.EntitiesWithTags<TestAlpha>()
                .WithPriority(1)
                .OnAdded((_, _) => values.Add(100));

            AddAlphas(env.Accessor, 1);
            env.StepFixedFrames(1);
            AddAlphas(env.Accessor, 1);

            NAssert.AreEqual(new[] { -100, 1, 100, -100, 100 }, values.AsArray().ToArray());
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
