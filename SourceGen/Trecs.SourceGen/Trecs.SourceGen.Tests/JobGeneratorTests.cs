using System.Linq;
using NUnit.Framework;
using Trecs.SourceGen;

namespace Trecs.SourceGen.Tests;

/// <summary>
/// Compile-cleanliness tests for JobGenerator. The generator wraps user-written job structs
/// (partial structs implementing IJob/IJobFor) that have either an <c>Execute</c> method
/// decorated with <c>[ForEachEntity]</c> or one or more <c>[FromWorld]</c> fields. It emits
/// per-aspect lookup wiring and ScheduleParallel overloads that thread WorldAccessor's
/// JobScheduler dependency tracking through to the underlying Burst job.
/// </summary>
[TestFixture]
public class JobGeneratorTests
{
    [Test]
    public void IterationJob_WithReadAspect_CompilesCleanly()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct UpdateJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in PlayerView player) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_WithReadAndWriteAspect_CompilesCleanly()
    {
        // Read+write aspect surfaces both GetBufferReadForJob and GetBufferWriteForJob in
        // the emitted ScheduleParallel, plus IncludeWriteDep / TrackJobWrite paths in the
        // dependency tracking.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct CVel : Trecs.IEntityComponent { public float X; }
                public partial struct MoverView
                    : Trecs.IAspect, Trecs.IRead<CPos>, Trecs.IWrite<CVel> { }

                public struct MoverTag : Trecs.ITag { }

                public partial struct UpdateJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(MoverTag))]
                    public void Execute(in MoverView mover) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_WithFromWorldField_CompilesCleanly()
    {
        // [FromWorld] field surfaces the cross-entity NativeFactory wiring path.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct CMeal : Trecs.IEntityComponent { public float V; }

                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public partial struct MealView : Trecs.IAspect, Trecs.IRead<CMeal> { }

                public struct PlayerTag : Trecs.ITag { }
                public struct MealTag : Trecs.ITag { }

                public partial struct EatJob : Unity.Jobs.IJobFor
                {
                    [Trecs.FromWorld(Tag = typeof(MealTag))]
                    public MealView.NativeFactory MealLookup;

                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in PlayerView player) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_FromWorldPositionalCtorTag_CompilesCleanly()
    {
        // [FromWorld(typeof(Tag))] — positional-ctor shorthand on the FromWorld field.
        // Exercises the JobGenerator's hand-rolled FromWorld parser (now delegating
        // to InlineTagsParser.Parse) on the ConstructorArguments branch.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct CMeal : Trecs.IEntityComponent { public float V; }

                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public partial struct MealView : Trecs.IAspect, Trecs.IRead<CMeal> { }

                public struct PlayerTag : Trecs.ITag { }
                public struct MealTag : Trecs.ITag { }

                public partial struct EatJob : Unity.Jobs.IJobFor
                {
                    [Trecs.FromWorld(typeof(MealTag))]
                    public MealView.NativeFactory MealLookup;

                    [Trecs.ForEachEntity(typeof(PlayerTag))]
                    public void Execute(in PlayerView player) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_WithGlobalIndex_CompilesCleanly()
    {
        // [GlobalIndex] int on a component-iteration Execute method exercises the
        // NeedsGlobalIndexOffset wiring: the emitted job gets a private
        // __GlobalIndexOffset field, the call-site forwards
        // `__GlobalIndexOffset + i`, and the per-overload schedule path
        // assigns `__trecs_job.__GlobalIndexOffset = __trecs_queryIndexOffset`.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct GatherJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in CPos pos, [Trecs.GlobalIndex] int globalIndex) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_ComponentsModeWithEntityHandle_CompilesCleanly()
    {
        // Components-mode method takes an EntityHandle. JobGenerator should plumb
        // a hidden `__EntityHandles` NativeEntityHandleBuffer field through
        // the Execute shim and the per-group ScheduleParallel body.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct UpdateJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in CPos pos, Trecs.EntityHandle handle) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_AspectModeWithEntityHandle_CompilesCleanly()
    {
        // Aspect-mode method takes (in AspectType, EntityHandle). The aspect
        // ExtraParamOrder list should record the EntityHandle and the Execute
        // call args should append `__EntityHandles[i]` after the aspect.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct UpdateJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in PlayerView player, Trecs.EntityHandle handle) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_AspectModeWithEntityIndexAndEntityHandle_CompilesCleanly()
    {
        // Both EntityIndex and EntityHandle on the same aspect-mode method —
        // they're independent; ExtraParamOrder preserves declaration order so
        // the call args land in the right slots.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct UpdateJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(
                        in PlayerView player,
                        Trecs.EntityIndex ei,
                        Trecs.EntityHandle handle
                    ) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void DeferredParallelJob_BothScheduleOverloadsCompileCleanly()
    {
        // The count reaches Schedule as a NativeList length or an int* rather than an int. Both
        // emitted overloads are exercised from a caller so the generated signatures have to
        // actually bind.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct MoverTag : Trecs.ITag { }

                public partial struct DeferredJob
                {
                    [Unity.Collections.NativeDisableParallelForRestriction]
                    [Trecs.FromWorld(Tag = typeof(MoverTag))]
                    public Trecs.NativeComponentLookupWrite<CPos> Positions;

                    [Trecs.FromWorld]
                    public Trecs.NativeWorldAccessor World;

                    public void Execute(int index) { }
                }

                public static class Caller
                {
                    public static unsafe void Go(
                        Trecs.WorldAccessor world,
                        Unity.Collections.NativeList<int> counts,
                        int* countPtr)
                    {
                        var job = new DeferredJob();
                        job.ScheduleParallel(world, counts, 32);
                        job.ScheduleParallel(world, countPtr, 32);
                    }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void LookupMatchByComponents_TakesNoTagSetAndResolvesWithEmptyTags()
    {
        // The caller schedules with no TagSet: the lookup covers every group holding CPos.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }

                public partial struct ReadJob : Unity.Jobs.IJob
                {
                    [Trecs.FromWorld(MatchByComponents = true)]
                    public Trecs.NativeComponentLookupRead<CPos> Positions;

                    public void Execute() { }
                }

                public static class Caller
                {
                    public static void Go(Trecs.WorldAccessor world) => new ReadJob().Schedule(world);
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        var generated = string.Join("\n", run.GeneratedTrees.Select(t => t.ToString()));
        StringAssert.Contains("Positions, TagSet.Null);", generated, run.Format());
    }

    [Test]
    public void JobWithTagSetParams_PlansEachTagSetOnItsOwn()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                public partial struct MoveJob
                {
                    [Trecs.FromWorld(Tag = typeof(PlayerTag))]
                    public Trecs.NativeComponentLookupRead<CPos> Optional;

                    [Trecs.FromWorld]
                    public Trecs.NativeComponentLookupRead<CPos> Required;

                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    public void Execute(in CPos pos) { }
                }

                public static class Caller
                {
                    public static void Go(Trecs.WorldAccessor world, Trecs.TagSet tags)
                    {
                        new MoveJob().ScheduleParallel(world, tags);
                        new MoveJob().ScheduleParallel(world, tags, tags);
                    }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
    }

    [Test]
    public void EntityCallbacks_RegisterWithTheSystem()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct CHits : Trecs.IEntityComponent { public int Value; }
                public partial struct CTotal : Trecs.IEntityComponent { public int Value; }
                public struct PlayerTag : Trecs.ITag { }
                public struct WorldTag : Trecs.ITag { }

                public partial class HitSystem : Trecs.ISystem
                {
                    [Trecs.OnAdded(Priority = 3)]
                    [Trecs.OnRemoved]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void Count(
                        Trecs.EntityIndex entity,
                        ref CPos pos,
                        [Trecs.FromWorld(MatchByComponents = true)] in Trecs.NativeComponentLookupWrite<CHits> hits,
                        [Trecs.FromSingleEntity(typeof(WorldTag))] ref CTotal total,
                        in Trecs.NativeWorldAccessor world
                    ) { }

                    [Trecs.OnAdded]
                    [Trecs.ForEachEntity(MatchByComponents = true)]
                    void Log(in CPos pos) { }

                    [Trecs.OnRemoved(AutoRegister = false)]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void Note(Trecs.EntityHandle entity, [Trecs.PassThroughArgument] int amount) { }

                    public void OnReady()
                    {
                        RegisterNote(World, 2).Dispose();
                    }

                    public void Execute() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(CallbackGenerators(), source);

        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        var generated = string.Join("\n", run.GeneratedTrees.Select(t => t.ToString()));
        StringAssert.Contains("RegisterCount(__world.Accessor);", generated, run.Format());
        StringAssert.Contains("RegisterLog(__world.Accessor);", generated, run.Format());
        StringAssert.DoesNotContain("RegisterNote(__world.Accessor);", generated, run.Format());
        StringAssert.Contains(
            "3, EntityCallbackEvents.Added | EntityCallbackEvents.Removed",
            generated,
            run.Format()
        );
        StringAssert.DoesNotContain("ScheduleParallel_", generated, run.Format());
    }

    [Test]
    public void SystemsWithoutExecute_GetNoExecuteEntry()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                public partial class Marker : Trecs.ISystem { }

                public partial class ClassHandler : Trecs.ISystem
                {
                    [Trecs.OnAdded]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    void Log(in CPos pos) { }
                }

                public partial struct StructHandler : Trecs.ISystem
                {
                    [Trecs.OnRemoved]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void Log(in CPos pos) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(CallbackGenerators(), source);

        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        var generated = string.Join("\n", run.GeneratedTrees.Select(t => t.ToString()));
        StringAssert.Contains("RegisterLog(__world.Accessor);", generated, run.Format());
        StringAssert.DoesNotContain("IExecuteIn", generated, run.Format());
    }

    [Test]
    public void EntityCallback_ThatCannotRegister_Reports()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                public partial class Bad : Trecs.ISystem
                {
                    [Trecs.OnAdded]
                    [Trecs.ForEachEntity]
                    static void NeedsCriteria(in CPos pos) { }

                    [Trecs.OnAdded]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void NeedsManualRegister(in CPos pos, [Trecs.PassThroughArgument] int amount) { }

                    [Trecs.OnAdded]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void NeedsJob(in CPos pos, [Trecs.GlobalIndex] int index) { }

                    [Trecs.OnRemoved]
                    void NeedsForEachEntity(in CPos pos) { }

                    public void Execute() { }
                }

                public static partial class OutsideSystem
                {
                    [Trecs.OnRemoved]
                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    static void NeedsManualRegister(in CPos pos) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(CallbackGenerators(), source);

        Assert.That(run.GenErrors.Count(d => d.Id == "TRECS132"), Is.EqualTo(5), run.Format());
    }

    static Microsoft.CodeAnalysis.IIncrementalGenerator[] CallbackGenerators() =>
        new Microsoft.CodeAnalysis.IIncrementalGenerator[]
        {
            new AutoSystemGenerator(),
            new AutoJobGenerator(),
            new ForEachGenerator(),
            new EntityComponentGenerator(),
        };

    [Test]
    public void JobWithEntityIndexParam_KeepsTheUnplannedPath()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }

                public partial struct ReadJob : Unity.Jobs.IJob
                {
                    [Trecs.FromWorld]
                    public Trecs.NativeComponentRead<CPos> Position;

                    public void Execute() { }
                }

                public static class Caller
                {
                    public static void Go(Trecs.WorldAccessor world, Trecs.EntityIndex index) =>
                        new ReadJob().Schedule(world, index);
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        var generated = string.Join("\n", run.GeneratedTrees.Select(t => t.ToString()));
        StringAssert.DoesNotContain("JobScheduleRequest", generated, run.Format());
    }

    [Test]
    public void DeferredParallelJob_WithoutAllowUnsafe_EmitsOnlyNativeListOverload()
    {
        // The int* overload would be CS0227 in an assembly without AllowUnsafeBlocks. The
        // stubs are unsafe themselves, so only the generated trees are checked.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct MoverTag : Trecs.ITag { }

                public partial struct DeferredJob
                {
                    [Unity.Collections.NativeDisableParallelForRestriction]
                    [Trecs.FromWorld(Tag = typeof(MoverTag))]
                    public Trecs.NativeComponentLookupWrite<CPos> Positions;

                    public void Execute(int index) { }
                }

                public static class Caller
                {
                    public static void Go(
                        Trecs.WorldAccessor world,
                        Unity.Collections.NativeList<int> counts)
                    {
                        new DeferredJob().ScheduleParallel(world, counts, 32);
                    }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source,
            allowUnsafe: false
        );

        var deferredTrees = run
            .GeneratedTrees.Where(t => t.ToString().Contains("partial struct DeferredJob"))
            .ToList();
        Assert.That(deferredTrees, Has.Count.EqualTo(1), run.Format());
        var emitted = deferredTrees[0].ToString();
        Assert.That(emitted, Does.Contain("NativeList<TCount> forEachCount"), run.Format());
        Assert.That(emitted, Does.Not.Contain("int* forEachCount"), run.Format());

        var errorsInJobOrCaller = run.CompileErrors.Where(d =>
            d.Location.SourceTree == deferredTrees[0]
            || d.Location.SourceTree?.ToString().Contains("class Caller") == true
        );
        Assert.That(errorsInJobOrCaller, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void CustomJob_OnlyFromGlobalEntityField_GetsSchedule()
    {
        // A singleton field alone makes a custom job: its Schedule must exist, so the
        // job picks up the dependency on the singleton's writers.
        const string source = """
            namespace Sample
            {
                public partial struct CScore : Trecs.IEntityComponent { public int Value; }

                public partial struct ReadScoreJob
                {
                    [Trecs.FromGlobalEntity]
                    Trecs.NativeComponentRead<CScore> _score;

                    public int Read() => _score.Value.Value;

                    public void Execute() { }
                }

                public static class Caller
                {
                    public static Unity.Jobs.JobHandle Go(Trecs.WorldAccessor world) =>
                        new ReadScoreJob().Schedule(world);
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_BatchSizeIsOptional()
    {
        // innerloopBatchCount trails the other optional parameters.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct MoverTag : Trecs.ITag { }

                public partial struct MoveJob : Unity.Jobs.IJobFor
                {
                    [Trecs.ForEachEntity(Tag = typeof(MoverTag))]
                    public void Execute(ref CPos pos) { }
                }

                public static class Caller
                {
                    public static void Go(Trecs.WorldAccessor world)
                    {
                        var job = new MoveJob();
                        job.ScheduleParallel(world);
                        job.ScheduleParallel(world, default, 64);
                    }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void IterationJob_FromWorldGenericAttribute_CompilesCleanly()
    {
        // [FromWorld<Tag>] — C# 11 generic-attribute shorthand on the FromWorld field.
        // Exercises the JobGenerator's hand-rolled FromWorld parser on the
        // TypeArguments branch.
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public partial struct CMeal : Trecs.IEntityComponent { public float V; }

                public partial struct PlayerView : Trecs.IAspect, Trecs.IRead<CPos> { }
                public partial struct MealView : Trecs.IAspect, Trecs.IRead<CMeal> { }

                public struct PlayerTag : Trecs.ITag { }
                public struct MealTag : Trecs.ITag { }

                public partial struct EatJob : Unity.Jobs.IJobFor
                {
                    [Trecs.FromWorld<MealTag>]
                    public MealView.NativeFactory MealLookup;

                    [Trecs.ForEachEntity<PlayerTag>]
                    public void Execute(in PlayerView player) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new JobGenerator(),
                new AspectGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }
}
