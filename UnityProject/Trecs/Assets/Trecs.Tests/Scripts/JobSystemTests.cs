using NUnit.Framework;
using Unity.Burst;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    /// <summary>
    /// Main-thread iteration system used as the ground-truth reference for the
    /// <c>[WrapAsJob]</c> parity test. The logic is intentionally trivial (add 7
    /// to <see cref="TestInt"/>) — anything more elaborate would just make a
    /// parity mismatch harder to read without improving coverage.
    /// </summary>
    partial class JobParityMainThreadSystem : ISystem
    {
        [ForEachEntity(Tag = typeof(QId1))]
        void Move(ref TestInt value)
        {
            value.Value += 7;
        }

        public void Execute()
        {
            Move();
        }
    }

    /// <summary>
    /// Burst / job flavour of <see cref="JobParityMainThreadSystem"/>. Identical
    /// logic; the source generator produces a Burst-compiled <c>IJobFor</c> that
    /// the scheduling wrapper fires off each tick.
    /// </summary>
    [RunInBurst]
    partial class JobParityWrapAsJobSystem : ISystem
    {
        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void Move(ref TestInt value)
        {
            value.Value += 7;
        }

        public void Execute()
        {
            Move();
        }
    }

    /// <summary>
    /// Schedules a writer <c>[WrapAsJob]</c> three times in a single fixed tick.
    /// If the job scheduler's dependency tracking is honest, each scheduled writer
    /// waits on the previous one's handle before running — so every increment
    /// lands and the final value equals <c>initial + 3 * increment</c>. If
    /// dependency tracking were broken, Unity's safety system would throw on a
    /// write/write conflict, failing the test.
    /// </summary>
    [RunInBurst]
    partial class SequentialWriteJobSystem : ISystem
    {
        public int IncrementAmount;

        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void Increment(ref TestInt value, [PassThroughArgument] int amount)
        {
            value.Value += amount;
        }

        public void Execute()
        {
            Increment(IncrementAmount);
            Increment(IncrementAmount);
            Increment(IncrementAmount);
        }
    }

    /// <summary>
    /// Schedules two reader <c>[WrapAsJob]</c>s that both read
    /// <see cref="TestInt"/> in the same fixed tick. Correct behaviour is that
    /// the scheduler registers both as concurrent readers (read/read is not a
    /// conflict) and Unity's safety system doesn't throw on the second
    /// <c>ScheduleParallel</c> call. If dependency tracking mistakenly treated
    /// one of the reads as a writer, Unity would raise at schedule time.
    ///
    /// Verified post-condition: the component state is unchanged (readers did
    /// not mutate) — reading a handful of non-trivial values into a throwaway
    /// sum prevents Burst from compiling the methods into a literal no-op.
    /// </summary>
    [RunInBurst]
    partial class ConcurrentReadersJobSystem : ISystem
    {
        public int BallastA;
        public int BallastB;

        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void ReadA(in TestInt value, [PassThroughArgument] int ballast)
        {
            // Burst-visible use of `value` to prevent the job being optimised away.
            _ = value.Value ^ ballast;
        }

        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void ReadB(in TestInt value, [PassThroughArgument] int ballast)
        {
            _ = value.Value ^ ballast;
        }

        public void Execute()
        {
            ReadA(BallastA);
            ReadB(BallastB);
        }
    }

    /// <summary>
    /// Exercises the EntityHandle injection in a <c>[WrapAsJob]</c> method.
    /// AutoJobGenerator should emit a hidden NativeEntityHandleBuffer field on
    /// the generated job, populated per-group at schedule time, and dereference
    /// `__EntityHandles[i]` into the user method's EntityHandle parameter.
    /// </summary>
    [RunInBurst]
    partial class WrapAsJobEntityHandleSystem : ISystem
    {
        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void Tag(ref TestInt value, EntityHandle handle)
        {
            value.Value = handle.Id;
        }

        public void Execute()
        {
            Tag();
        }
    }

    /// <summary>
    /// Regression guard for issue #10 (<c>Tag&lt;T&gt;.Value cannot be burst compiled</c>):
    /// reads <see cref="Tag{T}.Value"/> from inside the Burst body and writes its
    /// raw int into <see cref="TestInt"/>. When <c>Tag&lt;T&gt;</c> cached its value
    /// in a mutable static field, Burst rejected the load with BC1040; routing
    /// through <see cref="TypeId{T}.Value"/> (a readonly Burst-constant) makes the
    /// load legal. Under AOT (standalone-osx) a regression here is a hard build
    /// failure, not a managed fallback.
    /// </summary>
    [RunInBurst]
    partial class WrapAsJobReadsTagValueSystem : ISystem
    {
        [ForEachEntity(Tag = typeof(QId1))]
        [WrapAsJob]
        static void Move(ref TestInt value)
        {
            value.Value = Tag<QId1>.Value.Value;
        }

        public void Execute()
        {
            Move();
        }
    }

    /// <summary>
    /// Covers the invariants that make the Trecs job scheduling layer safe to
    /// use: functional parity between main-thread and <c>[WrapAsJob]</c>
    /// variants, sequential write dependency tracking, and the read/read
    /// concurrency allowance. These tests run against EditMode (Unity job
    /// threads may or may not be active) — the point is that Unity's safety
    /// system doesn't throw and the emitted results match the main-thread
    /// reference.
    /// </summary>
    [TestFixture]
    public class JobSystemTests
    {
        const int EntityCount = 10;

        [Test]
        public void WrapAsJob_AndMainThread_ProduceSameResults()
        {
            using var envMain = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(new JobParityMainThreadSystem()),
                QTestEntityA.Template
            );
            using var envJob = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(new JobParityWrapAsJobSystem()),
                QTestEntityA.Template
            );

            SpawnEntities(envMain);
            SpawnEntities(envJob);

            envMain.StepFixedFrames(3);
            envJob.StepFixedFrames(3);

            var mainValues = CollectTestIntValues(envMain);
            var jobValues = CollectTestIntValues(envJob);

            NAssert.AreEqual(
                mainValues.Length,
                jobValues.Length,
                "Entity counts should match between the two worlds."
            );
            for (int i = 0; i < mainValues.Length; i++)
            {
                NAssert.AreEqual(
                    mainValues[i],
                    jobValues[i],
                    $"Entity {i}: [WrapAsJob] produced {jobValues[i]} but main-thread produced {mainValues[i]}."
                );
            }
        }

        [Test]
        public void SequentialWriteJobs_AllApply()
        {
            var system = new SequentialWriteJobSystem { IncrementAmount = 5 };
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(system),
                QTestEntityA.Template
            );

            SpawnEntities(env);

            // One fixed tick → Execute() schedules three sequential Increment jobs.
            env.StepFixedFrames(1);

            var values = CollectTestIntValues(env);
            for (int i = 0; i < values.Length; i++)
            {
                int expected = (i * 10) + 3 * 5;
                NAssert.AreEqual(
                    expected,
                    values[i],
                    $"Entity {i}: expected initial {i * 10} + 3×5 = {expected}, got {values[i]}. "
                        + "If fewer than 3 increments landed, dependency tracking is losing writes."
                );
            }
        }

        [Test]
        public void ConcurrentReaderJobs_ScheduleWithoutConflict()
        {
            var system = new ConcurrentReadersJobSystem { BallastA = 0x5A, BallastB = 0xA5 };
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(system),
                QTestEntityA.Template
            );

            SpawnEntities(env);

            var beforeValues = CollectTestIntValues(env);

            // The assertion here is "does not throw" — if the scheduler mis-tracks
            // either read as a write, Unity's safety system throws on the second
            // ScheduleParallel call and the test fails.
            env.StepFixedFrames(1);

            // Post-condition: readers did not mutate state.
            var afterValues = CollectTestIntValues(env);
            NAssert.AreEqual(beforeValues.Length, afterValues.Length);
            for (int i = 0; i < beforeValues.Length; i++)
            {
                NAssert.AreEqual(
                    beforeValues[i],
                    afterValues[i],
                    $"Entity {i}: readers mutated state from {beforeValues[i]} to {afterValues[i]}."
                );
            }
        }

        [Test]
        public void WrapAsJob_WithEntityHandleParameter_MaterializesPerEntityHandle()
        {
            // Each entity's TestInt.Value gets overwritten with its own EntityHandle.Id.
            // If the source-gen-emitted NativeEntityHandleBuffer plumbing is wrong,
            // we'd see all entities collapse to the same Id (single buffer slot reused),
            // a wrong index in the buffer, or zero/garbage Ids (uninitialized buffer).
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(new WrapAsJobEntityHandleSystem()),
                QTestEntityA.Template
            );

            var handles = new EntityHandle[EntityCount];
            var a = env.Accessor;
            for (int i = 0; i < EntityCount; i++)
            {
                handles[i] = a.AddEntity(Tag<QId1>.Value)
                    .Set(new TestInt { Value = -1 })
                    .Set(new TestFloat())
                    .AssertComplete()
                    .Handle;
            }
            a.Submit();

            env.StepFixedFrames(1);

            // After the job runs, each entity's TestInt.Value must equal its handle.Id.
            // We pull the value back via the handle (not via buffer index) so the
            // assertion stays robust if storage is reordered between submit and read.
            for (int i = 0; i < EntityCount; i++)
            {
                int actual = handles[i].Component<TestInt>(a).Read.Value;
                NAssert.AreEqual(
                    handles[i].Id,
                    actual,
                    $"Entity {i} (handle.Id={handles[i].Id}): job wrote {actual}. "
                        + "If actual is 0 the EntityHandles buffer wasn't populated; "
                        + "if it equals another entity's Id the per-iteration index is wrong."
                );
            }
        }

        [Test]
        public void WrapAsJob_ReadingTagValue_BurstCompilesAndMatches()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                b => b.AddSystem(new WrapAsJobReadsTagValueSystem()),
                QTestEntityA.Template
            );

            SpawnEntities(env);

            // The Burst job loads Tag<QId1>.Value from inside the compiled body.
            // Pre-fix this would fail Burst compilation (BC1040); the assertion
            // below additionally proves the value the job read matches the
            // managed-side Tag<QId1>.Value (i.e. the cross-domain value agrees).
            env.StepFixedFrames(1);

            int expected = Tag<QId1>.Value.Value;
            var values = CollectTestIntValues(env);
            NAssert.AreEqual(EntityCount, values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                NAssert.AreEqual(
                    expected,
                    values[i],
                    $"Entity {i}: Burst job read Tag<QId1>.Value as {values[i]} "
                        + $"but managed Tag<QId1>.Value is {expected}."
                );
            }
        }

        // ─── Helpers ────────────────────────────────────────────────────────────

        static void SpawnEntities(TestEnvironment env)
        {
            var a = env.Accessor;
            for (int i = 0; i < EntityCount; i++)
            {
                a.AddEntity(Tag<QId1>.Value)
                    .Set(new TestInt { Value = i * 10 })
                    .Set(new TestFloat())
                    .AssertComplete();
            }
            a.Submit();
        }

        /// <summary>
        /// Reads every QId1 entity's TestInt value in declaration order.
        /// Uses a simple query + ComponentBuffer rather than iterating via aspects
        /// to keep the comparison uncoupled from the aspect source generator.
        /// </summary>
        static int[] CollectTestIntValues(TestEnvironment env)
        {
            var a = env.Accessor;
            var group = a.WorldInfo.GetSingleGroupWithTags(Tag<QId1>.Value);
            var count = a.CountEntitiesWithTags(Tag<QId1>.Value);
            var buffer = a.ComponentBuffer<TestInt>(group).Read;
            var values = new int[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = buffer[i].Value;
            }
            return values;
        }
    }
}
