using System;
using NUnit.Framework;
using Unity.Collections;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    partial class SubmitCountingSystem : ISystem
    {
        public int Submitted;

        [OnSubmissionCompleted]
        void Count() => Submitted++;

        public void Execute() { }
    }

    // Hooks in Burst. Manual registers in Burst and ends in Burst at the first tick.
    [RunInBurst]
    partial struct BurstHookSystem : ISystem
    {
        readonly NativeList<int> _values;
        int _count;
        EntityCallbackSubscription _manual;

        public BurstHookSystem(NativeList<int> values)
            : this() => _values = values;

        [OnSubmissionCompleted]
        void Count() => _values.Add(++_count);

        [OnSubmissionStarted(AutoRegister = false)]
        void Manual() => _values.Add(-1);

        public void OnReady() => _manual = RegisterManual();

        public void Execute() => _manual.Dispose(World);
    }

    [TestFixture]
    public class WorldEventTests
    {
        #region SubmissionCompleted

        [Test]
        public void Event_SubmissionCompleted_FiresOnSubmit()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            int callCount = 0;
            var sub = a.Events.OnSubmissionCompleted(() => callCount++);

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();

            NAssert.Greater(callCount, 0, "SubmissionCompleted should fire on Submit");
            sub.Dispose();
        }

        [Test]
        public void Event_SubmissionCompleted_FiresEachSubmit()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            int callCount = 0;
            var sub = a.Events.OnSubmissionCompleted(() => callCount++);

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            int afterFirst = callCount;

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();

            NAssert.Greater(callCount, afterFirst, "Should fire on each submit");
            sub.Dispose();
        }

        #endregion

        #region Observer Dispose Stops Callbacks

        [Test]
        public void Event_SubscriptionDisposed_NoMoreCallbacks()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            int callCount = 0;
            var sub = a.Events.OnSubmissionCompleted(() => callCount++);

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            NAssert.AreEqual(1, callCount);

            sub.Dispose();

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            NAssert.AreEqual(1, callCount, "Should not fire after dispose");
        }

        #endregion

        #region Multiple Observers

        [Test]
        public void Event_MultipleObservers_AllFire()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;

            int count1 = 0,
                count2 = 0;
            var sub1 = a.Events.OnSubmissionCompleted(() => count1++);
            var sub2 = a.Events.OnSubmissionCompleted(() => count2++);

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();

            NAssert.AreEqual(1, count1);
            NAssert.AreEqual(1, count2);

            sub1.Dispose();
            sub2.Dispose();
        }

        #endregion

        #region Hooks

        [Test]
        public void AClassHook_RunsOnEachSubmit()
        {
            var system = new SubmitCountingSystem();
            using var env = EcsTestHelper.CreateEnvironment(
                builder => builder.AddSystem(system),
                TestTemplates.SimpleAlpha
            );

            int before = system.Submitted;
            for (int i = 0; i < 2; i++)
            {
                env.Accessor.AddEntity(TestTags.Alpha).AssertComplete();
                env.Accessor.Submit();
            }

            NAssert.AreEqual(before + 2, system.Submitted);
        }

        [Test]
        public void BurstHooks_KeepStructState_RunBetweenObserversByPriority_UntilBurstEndsOne()
        {
            using var values = new NativeList<int>(Allocator.Persistent);
            using var env = EcsTestHelper.CreateEnvironment(
                builder => builder.AddSystem(new BurstHookSystem(values)),
                TestTemplates.SimpleAlpha
            );
            var a = env.Accessor;
            using var before = a.Events.OnSubmissionCompleted(() => values.Add(-100), -1);
            using var after = a.Events.OnSubmissionCompleted(() => values.Add(100), 1);

            values.Clear();
            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            int count = values[2];
            NAssert.AreEqual(new[] { -1, -100, count, 100 }, values.AsArray().ToArray());

            env.StepFixedFrames(1);
            values.Clear();
            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            NAssert.AreEqual(3, values.Length);
            NAssert.AreEqual(new[] { -100, values[1], 100 }, values.AsArray().ToArray());
            NAssert.Greater(values[1], count);
        }

        [Test]
        public void AnObserver_CanSubscribeToAnotherEvent_WhileItRuns()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            int inner = 0;
            IDisposable innerSubscription = null;
            using var outer = a.Events.OnSubmissionStarted(() =>
                innerSubscription ??= a.Events.OnSubmissionCompleted(() => inner++)
            );

            a.AddEntity(TestTags.Alpha).AssertComplete();
            a.Submit();
            innerSubscription.Dispose();

            NAssert.AreEqual(1, inner);
        }

        #endregion
    }
}
