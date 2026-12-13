using System;
using NUnit.Framework;
using Trecs.Internal;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    /// <summary>
    /// Interpolation subsystem tests — the framework copies current component values into
    /// <see cref="InterpolatedPrevious{T}"/> each fixed tick and blends them into
    /// <see cref="Interpolated{T}"/> each variable tick.
    /// </summary>
    [TestFixture]
    public class InterpolationTests
    {
        static Template InterpolatedIntTemplate =>
            new Template(
                debugName: "InterpolatedIntTemplate",
                localBaseTemplates: Array.Empty<Template>(),
                partitions: Array.Empty<TagSet>(),
                localComponentDeclarations: new IComponentDeclaration[]
                {
                    new ComponentDeclaration<TestInt>(
                        null,
                        null,
                        null,
                        null,
                        null,
                        default(TestInt)
                    ),
                    new ComponentDeclaration<Interpolated<TestInt>>(
                        null,
                        null,
                        null,
                        null,
                        null,
                        default(Interpolated<TestInt>)
                    ),
                    new ComponentDeclaration<InterpolatedPrevious<TestInt>>(
                        null,
                        null,
                        null,
                        null,
                        null,
                        default(InterpolatedPrevious<TestInt>)
                    ),
                },
                localTags: new Tag[] { TestTags.Alpha }
            );

        // ─── SetInterpolated extension ─────────────────────────────────────────

        [Test]
        public void SetInterpolated_InitializesAllThreeComponents()
        {
            using var env = EcsTestHelper.CreateEnvironment(InterpolatedIntTemplate);
            var a = env.Accessor;

            a.AddEntity(TestTags.Alpha)
                .SetInterpolated(new TestInt { Value = 42 })
                .AssertComplete();
            a.Submit();

            var entity = a.Query().WithTags(TestTags.Alpha).SingleHandle();

            NAssert.AreEqual(42, entity.Component<TestInt>(a).Read.Value);
            NAssert.AreEqual(42, entity.Component<Interpolated<TestInt>>(a).Read.Value.Value);
            NAssert.AreEqual(
                42,
                entity.Component<InterpolatedPrevious<TestInt>>(a).Read.Value.Value
            );
        }

        [Test]
        public void SetInterpolated_PreviousMatchesCurrentOnInitialization()
        {
            using var env = EcsTestHelper.CreateEnvironment(InterpolatedIntTemplate);
            var a = env.Accessor;

            a.AddEntity(TestTags.Alpha).SetInterpolated(new TestInt { Value = 7 }).AssertComplete();
            a.Submit();

            var entity = a.Query().WithTags(TestTags.Alpha).SingleHandle();
            var current = entity.Component<TestInt>(a).Read.Value;
            var previous = entity.Component<InterpolatedPrevious<TestInt>>(a).Read.Value.Value;

            NAssert.AreEqual(
                current,
                previous,
                "Previous should equal current at initialization so the first variable-update frame has no visible jump"
            );
        }

        // ─── InterpolatedPreviousSaver ────────────────────────────────────────

        [Test]
        public void InterpolatedPreviousSaver_CopiesCurrentIntoPreviousOnSave()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddInterpolatedPreviousSaver(new InterpolatedPreviousSaver<TestInt>()),
                InterpolatedIntTemplate
            );
            var a = env.Accessor;

            a.AddEntity(TestTags.Alpha).SetInterpolated(new TestInt { Value = 1 }).AssertComplete();
            a.Submit();

            // Mutate current to simulate a fixed tick advancing state.
            var entity = a.Query().WithTags(TestTags.Alpha).SingleHandle();
            entity.Component<TestInt>(a).Write.Value = 100;

            // One tick drives the saver via the fixed-update loop.
            env.World.Tick();
            env.World.LateTick();

            entity = a.Query().WithTags(TestTags.Alpha).SingleHandle();
            NAssert.AreEqual(
                100,
                entity.Component<InterpolatedPrevious<TestInt>>(a).Read.Value.Value,
                "After a tick, Previous should have been updated to the current value"
            );
        }

        [Test]
        public void InterpolatedPreviousSaver_ComponentTypeMatchesT()
        {
            var saver = new InterpolatedPreviousSaver<TestInt>();
            NAssert.AreEqual(typeof(TestInt), saver.ComponentType);
        }

        [Test]
        public void InterpolatedPreviousSaverManager_RejectsDuplicateRegistrations()
        {
            NAssert.Catch<TrecsException>(() =>
            {
                using var _ = EcsTestHelper.CreateEnvironment(
                    b =>
                        b.AddInterpolatedPreviousSaver(new InterpolatedPreviousSaver<TestInt>())
                            .AddInterpolatedPreviousSaver(new InterpolatedPreviousSaver<TestInt>()),
                    InterpolatedIntTemplate
                );
            });
        }

        // ─── Generated interpolator system ─────────────────────────────────────

        [Test]
        public void GeneratedInterpolatorSystem_WritesInterpolated()
        {
            var template = new Template(
                debugName: "InterpolatedIntTemplate",
                localBaseTemplates: Array.Empty<Template>(),
                partitions: Array.Empty<TagSet>(),
                localComponentDeclarations: new IComponentDeclaration[]
                {
                    new ComponentDeclaration<TestInt>(
                        null,
                        null,
                        null,
                        null,
                        true,
                        default(TestInt)
                    ),
                },
                localTags: new Tag[] { TestTags.Alpha }
            );
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddTestInterpolators(),
                template
            );
            var a = env.Accessor;
            a.AddEntity(TestTags.Alpha)
                .SetInterpolated(new TestInt { Value = 42 })
                .AssertComplete();
            a.Submit();
            var entity = a.Query().WithTags(TestTags.Alpha).SingleHandle();

            entity.Component<TestInt>(a).Write.Value = 7;
            env.StepFixedFrames(1);

            NAssert.AreEqual(7, entity.Component<Interpolated<TestInt>>(a).Read.Value.Value);
        }

        // ─── InterpolationUtil.CalculatePercentThroughFixedFrame ───────────────
        //
        // The percent is computed from the world's variable/fixed elapsed/delta
        // time state. We can't directly set those in tests, but we can verify the
        // mathematical behaviour by constructing a world and letting it tick —
        // at t=0 before the first fixed tick completes the result should be 0.

        [Test]
        public void CalculatePercentThroughFixedFrame_BeforeFirstFixedTick_ReturnsZero()
        {
            using var env = EcsTestHelper.CreateEnvironment();
            var percent = InterpolationUtil.CalculatePercentThroughFixedFrame(env.Accessor);
            NAssert.AreEqual(0f, percent);
        }
    }

    static class TestInterpolators
    {
        [GenerateInterpolatorSystem("TestIntInterpolatedUpdater", "TestInterpolators")]
        internal static void InterpolateTestInt(
            in TestInt previous,
            in TestInt current,
            ref TestInt result,
            float t
        ) => result = current;
    }
}
