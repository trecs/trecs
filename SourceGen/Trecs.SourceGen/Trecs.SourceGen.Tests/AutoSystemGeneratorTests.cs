using System.Linq;
using NUnit.Framework;
using Trecs.SourceGen;

namespace Trecs.SourceGen.Tests;

/// <summary>
/// Compile-cleanliness tests for AutoSystemGenerator. The generator emits a partial that
/// adds <c>: Trecs.Internal.ISystemInternal</c> to the user's ISystem class and provides
/// the <c>WorldAccessor _world</c> field, <c>World</c> property, explicit interface impls
/// for <c>ISystemInternal.World</c> / <c>ISystemInternal.Ready</c> / <c>ISystemInternal.Shutdown</c>,
/// and calls to the <c>OnReady</c> and <c>OnShutdown</c> that the system declares. Regressions
/// usually surface as the emitted partial failing to merge with the user's class (wrong
/// type-parameter list, missing namespace, duplicated explicit-interface members).
/// </summary>
[TestFixture]
public class AutoSystemGeneratorTests
{
    [Test]
    public void MinimalSystem_CompilesCleanly()
    {
        const string source = """
            namespace Sample
            {
                public partial class MySystem : Trecs.ISystem
                {
                    public void Execute() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(
            run.GeneratedTrees,
            Is.Not.Empty,
            "Expected the generator to emit at least one file."
        );
    }

    [Test]
    public void GenericSystem_PreservesTypeParameterListAndConstraints()
    {
        // Regression guard: AutoSystemGenerator captures the user's type-parameter list and
        // constraint clauses verbatim. Dropping either would cause CS0260 (mismatched
        // partials) or a constraint mismatch error when the partials merge.
        const string source = """
            namespace Sample
            {
                public partial class GenericSystem<T> : Trecs.ISystem where T : struct
                {
                    public void Execute() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
    }

    [Test]
    public void NestedSystem_CompilesCleanly()
    {
        // ISystem classes nested inside a partial outer type need the generator to emit
        // matching outer-type scopes (same constraint as components).
        const string source = """
            namespace Sample
            {
                public partial class Outer
                {
                    public partial class InnerSystem : Trecs.ISystem
                    {
                        public void Execute() { }
                    }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
    }

    [Test]
    public void StructSystem_CompilesCleanly()
    {
        const string source = """
            namespace Sample
            {
                public partial struct MySystem : Trecs.ISystem
                {
                    public int Count;

                    public void OnReady() => Count = World.IsCreated ? 1 : 0;

                    public void Execute() => Count++;
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
    }

    [Test]
    public void StructSystem_WithWhatOnlyAClassSupports_EmitsTrecs133()
    {
        const string source = """
            namespace Sample
            {
                public struct CValue : Trecs.IEntityComponent { }
                public struct SomeTag : Trecs.ITag { }

                [Trecs.RunInBurst]
                public partial struct ManagedSystem : Trecs.ISystem
                {
                    public string Name;
                    public void Execute() { }
                }

                public partial struct GenericSystem<T> : Trecs.ISystem where T : unmanaged
                {
                    public void Execute() { }
                }

                public partial struct IteratingSystem : Trecs.ISystem
                {
                    [Trecs.ForEachEntity(typeof(SomeTag))]
                    void Visit(in CValue value) { }

                    public void Execute() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.GenErrors.Count(d => d.Id == "TRECS133"), Is.EqualTo(3), run.Format());
    }

    [Test]
    public void LifecycleHooks_AreCalledOnlyWhenDeclared()
    {
        const string source = """
            namespace Sample
            {
                public partial class WithHooks : Trecs.ISystem
                {
                    public void Execute() { }
                    public void OnReady() { }
                    public void OnShutdown() { }
                }

                public partial class WithoutHooks : Trecs.ISystem
                {
                    public void Execute() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
        string Generated(string system) =>
            run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains($"class {system}"));
        Assert.That(
            Generated("WithHooks"),
            Does.Contain("OnReady();").And.Contain("OnShutdown();")
        );
        Assert.That(
            Generated("WithoutHooks"),
            Does.Not.Contain("OnReady();").And.Not.Contain("OnShutdown();")
        );
    }

    [Test]
    public void EventHooks_RegisterPerMethod_AndAStructHookRunsInBurst()
    {
        const string source = """
            namespace Sample
            {
                public partial class ClassSystem : Trecs.ISystem
                {
                    [Trecs.OnDeserializeCompleted(Priority = 3)]
                    void Reset() { }

                    [Trecs.OnSubmissionCompleted(AutoRegister = false)]
                    [Trecs.OnDeserializeCompleted(AutoRegister = false)]
                    [Trecs.OnSubmissionStarted]
                    internal void Manual() { }
                }

                [Trecs.RunInBurst]
                public partial struct StructSystem : Trecs.ISystem
                {
                    int _count;

                    [Trecs.OnSubmissionCompleted]
                    [Trecs.OnDeserializeCompleted]
                    void Count() => _count++;
                }

                public partial class Invalid : Trecs.ISystem
                {
                    [Trecs.OnSubmissionCompleted]
                    static void Static() { }

                    [Trecs.OnSubmissionCompleted]
                    void WithParameter(int value) { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.GenErrors.Count(d => d.Id == "TRECS135"), Is.EqualTo(2), run.Format());
        string Generated(string system) =>
            run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains($" {system} :"));
        Assert.That(
            Generated("ClassSystem"),
            Does.Contain(
                    "__world.RegisterEventHook(0, Trecs.Internal.WorldEvent.DeserializeCompleted, 3);"
                )
                .And.Contain(
                    "__world.RegisterEventHook(1, Trecs.Internal.WorldEvent.SubmissionStarted, 0);"
                )
                .And.Contain("internal EntityCallbackSubscription RegisterManual()")
                .And.Contain(
                    "var __subscription = __world.RegisterEventHook(1, Trecs.Internal.WorldEvent.SubmissionCompleted, 0);"
                )
                .And.Contain(
                    "__world.AddEventHook(__subscription, Trecs.Internal.WorldEvent.DeserializeCompleted, 0);"
                )
                .And.Contain("case 0: Reset(); break;")
                .And.Contain("case 1: Manual(); break;")
        );
        Assert.That(
            Generated("StructSystem"),
            Does.Contain("WorldEvent.SubmissionCompleted, 0")
                .And.Contain("WorldEvent.DeserializeCompleted, 0")
                .And.Contain("case 0: CountInBurst(); break;")
                .And.Not.Contain("case 1:")
                .And.Contain("static void CountInBurst(in JobData system)")
        );
    }

    static GeneratorRun RunSystemAndJobGenerators(string source) =>
        GeneratorTestHarness.Run(
            new Microsoft.CodeAnalysis.IIncrementalGenerator[]
            {
                new AutoSystemGenerator(),
                new AutoJobGenerator(),
                new JobGenerator(),
                new EntityComponentGenerator(),
            },
            source
        );

    static string Generated(GeneratorRun run, string type, string part) =>
        string.Concat(
            run.GeneratedTrees.Select(t => t.ToString())
                .Where(t => t.Contains($"struct {type}") && t.Contains(part))
        );

    [Test]
    public void RunInBurst_OnTheSystem_PutsItsEntriesInBurst_AndAMethodOverridesIt()
    {
        const string source = """
            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }
                public struct PlayerTag : Trecs.ITag { }

                [Trecs.RunInBurst(FloatMode = Unity.Burst.FloatMode.Deterministic)]
                public partial struct InBurst : Trecs.ISystem
                {
                    public void Execute() { }
                    public void OnReady() { }

                    [Trecs.RunInBurst(false)]
                    public void OnShutdown() { }

                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    [Trecs.WrapAsJob]
                    static void Move(ref CPos pos) => pos.X += 1;
                }

                [Unity.Burst.BurstCompile]
                public partial struct WithBurstCompile : Trecs.ISystem
                {
                    public void Execute() { }
                }

                public partial struct InCSharp : Trecs.ISystem
                {
                    public string Name;

                    public void Execute() { }

                    [Trecs.ForEachEntity(Tag = typeof(PlayerTag))]
                    [Trecs.WrapAsJob]
                    static void Move(ref CPos pos) => pos.X += 1;
                }
            }
            """;

        var run = RunSystemAndJobGenerators(source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
        const string deterministic = "BurstCompile(FloatMode = (global::Unity.Burst.FloatMode)2)";
        var inBurst = Generated(run, "InBurst", "ISystemInternal");
        Assert.That(
            inBurst,
            Does.Contain("ExecuteInBurst(JobData.Of(ref system))").And.Contain("OnReadyInBurst();")
        );
        Assert.That(inBurst, Does.Contain("OnShutdown();").And.Not.Contain("OnShutdownInBurst"));
        Assert.That(inBurst, Does.Contain(deterministic));
        Assert.That(Generated(run, "InBurst", "_Move_AutoJob"), Does.Contain(deterministic));
        Assert.That(
            Generated(run, "WithBurstCompile", "ISystemInternal"),
            Does.Contain("ExecuteInBurst(JobData.Of(ref system))")
        );
        var inCSharp = Generated(run, "InCSharp", "ISystemInternal");
        Assert.That(
            inCSharp,
            Does.Contain("RunExecute() => Execute();").And.Not.Contain("BurstCompile")
        );
        Assert.That(Generated(run, "InCSharp", "_Move_AutoJob"), Does.Not.Contain("BurstCompile"));
    }

    [Test]
    public void BurstByDefault_PutsSystemsAndJobsInBurst_UnlessTheySayFalse()
    {
        const string source = """
            [assembly: Trecs.TrecsSourceGenSettings(BurstByDefault = true)]

            namespace Sample
            {
                public partial struct CPos : Trecs.IEntityComponent { public float X; }

                public partial struct Auto : Trecs.ISystem
                {
                    public void Execute() { }
                }

                [Trecs.RunInBurst(false)]
                public partial struct OptedOut : Trecs.ISystem
                {
                    public string Name;
                    public void Execute() { }
                }

                public partial struct AutoJob
                {
                    [Trecs.ForEachEntity(MatchByComponents = true)]
                    public void Execute(ref CPos pos) => pos.X += 1;
                }

                [Trecs.RunInBurst(false)]
                public partial struct OptedOutJob
                {
                    [Trecs.ForEachEntity(MatchByComponents = true)]
                    public void Execute(ref CPos pos) => pos.X += 1;
                }

                [Unity.Burst.BurstCompile]
                public partial struct OwnAttributeJob
                {
                    [Trecs.ForEachEntity(MatchByComponents = true)]
                    public void Execute(ref CPos pos) => pos.X += 1;
                }
            }
            """;

        var run = RunSystemAndJobGenerators(source);

        // A repeated [BurstCompile] on OwnAttributeJob would be a compile error.
        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(
            Generated(run, "Auto", "ISystemInternal"),
            Does.Contain("ExecuteInBurst(JobData.Of(ref system))")
        );
        Assert.That(
            Generated(run, "OptedOut", "ISystemInternal"),
            Does.Contain("RunExecute() => Execute();")
        );
        Assert.That(
            Generated(run, "AutoJob", "IWorldJobFor"),
            Does.Contain("[Unity.Burst.BurstCompile]")
        );
        Assert.That(
            Generated(run, "OptedOutJob", "IWorldJobFor"),
            Does.Not.Contain("BurstCompile")
        );
    }

    [Test]
    public void BurstCompile_OnAStaticMethod_PutsBurstCompileOnTheSystem_AndRunInBurstThereEmitsTrecs134()
    {
        const string source = """
            namespace Sample
            {
                public struct Pair { public int A; public bool B; }

                public partial class Direct : Trecs.ISystem
                {
                    public void Execute() => Sum(default, new Pair(), out _);

                    [Unity.Burst.BurstCompile]
                    static void Sum(in Trecs.WorldAccessor world, in Pair pair, out int sum) => sum = pair.A;
                }

                public partial class Wrapped : Trecs.ISystem
                {
                    public void Execute() { }

                    [Trecs.RunInBurst]
                    static void Helper(int value) { }
                }
            }
            """;

        var run = RunSystemAndJobGenerators(source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(
            string.Concat(
                run.GeneratedTrees.Select(t => t.ToString())
                    .Where(t => t.Contains("partial class Direct"))
            ),
            Does.Contain("[Unity.Burst.BurstCompile]")
        );
        Assert.That(
            run.GenErrors.Select(d => d.Id),
            Is.EqualTo(new[] { "TRECS134" }),
            run.Format()
        );
    }

    [Test]
    public void BurstAttribute_WhereItCannotApply_EmitsTrecs134()
    {
        const string source = """
            namespace Sample
            {
                public partial class ClassSystem : Trecs.ISystem
                {
                    [Trecs.RunInBurst]
                    public void Execute() { }
                }

                public partial struct MethodBurstCompile : Trecs.ISystem
                {
                    [Unity.Burst.BurstCompile]
                    public void Execute() { }
                }

                public partial struct HelperInBurst : Trecs.ISystem
                {
                    public void Execute() { }

                    [Trecs.RunInBurst]
                    void Helper() { }
                }
            }
            """;

        var run = GeneratorTestHarness.Run(new AutoSystemGenerator(), source);

        Assert.That(run.GenErrors.Count(d => d.Id == "TRECS134"), Is.EqualTo(3), run.Format());
    }

    [Test]
    public void NestedNamespace_EmitsFullNamespace()
    {
        const string source = """
            namespace Outer
            {
                namespace Inner
                {
                    public partial struct CPos : Trecs.IEntityComponent { public float X; }
                    public struct UnitTag : Trecs.ITag { }

                    [Trecs.RunInBurst]
                    public partial struct NestedSystem : Trecs.ISystem
                    {
                        [Trecs.ForEachEntity(typeof(UnitTag))]
                        [Trecs.WrapAsJob]
                        static void Step(ref CPos pos) => pos.X += 1;

                        public void Execute() => Step();
                    }
                }
            }
            """;

        var run = RunSystemAndJobGenerators(source);

        Assert.That(run.CompileErrors, Is.Empty, run.Format());
        Assert.That(run.GenErrors, Is.Empty, run.Format());
        Assert.That(
            Generated(run, "NestedSystem", "ISystemInternal"),
            Does.Contain("namespace Outer.Inner")
        );
    }
}
