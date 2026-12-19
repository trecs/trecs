# Jobs & Burst

Trecs integrates with [Unity's job system and Burst compiler](https://docs.unity3d.com/Packages/com.unity.burst@latest) for parallel entity processing. You can write job structs directly — the source generator handles scheduling, [dependency tracking](dependency-tracking.md), and field auto-wiring — or annotate a single static method with `[WrapAsJob]` and let the generator emit the job struct for you.

## Opting into Burst

Burst is **opt-in**, matching Unity's convention. Hand-written job structs compile with Burst when decorated with `[BurstCompile]` or `[RunInBurst]`. For code whose entry point Trecs generates, use `[RunInBurst]`:

- **On a system type**, `[RunInBurst]` compiles its `[WrapAsJob]` jobs, its static entity callbacks, and — on a `partial struct` system — its `Execute`, `OnReady`, `OnShutdown`, and frame event hooks with Burst. (`[BurstCompile]` on the system type behaves identically.)
- **On an individual method** (`[WrapAsJob]`, `[OnAdded]`/`[OnRemoved]`, or a struct system's lifecycle/hook method), `[RunInBurst]` overrides the system setting. Use `[RunInBurst(false)]` to keep a specific method in C#.
- **`[RunInBurst]` accepts `[BurstCompile]` options** such as `FloatMode` and `OptimizeFor`; Trecs forwards them onto the generated `[BurstCompile]` attributes.
- **Do not apply `[BurstCompile]` directly to Trecs-invoked system methods** (`[WrapAsJob]`, entity callbacks, or frame event hooks) — the analyzer rejects that with `TRECS134`. Reserve `[BurstCompile]` on system methods for standalone `static` helpers that your own C# code calls directly (see [Burst helper methods in a class system](#burst-work-in-a-system)).

To enable Burst across an entire assembly by default, add an assembly attribute:

```csharp
[assembly: TrecsSourceGenSettings(BurstByDefault = true)]
```

With `BurstByDefault = true`, Trecs compiles generated system and job entry points with Burst unless overridden by `[RunInBurst(false)]`. Job structs that specify their own `[BurstCompile]` options retain them.

## `[WrapAsJob]` — the simplest approach

Annotate a `static` `[ForEachEntity]` method with `[WrapAsJob]` and Trecs generates a parallel job automatically. Add `[RunInBurst]` on the system (or method) to compile the generated job with Burst:

```csharp
// From Sample 05 — Job System
[RunInBurst]
public partial class ParticleMoveSystem : ISystem
{
    [ForEachEntity(typeof(SampleTags.Particle))]
    [WrapAsJob]
    static void Execute(
        in Velocity velocity,
        ref Position position,
        in ConcurrentWorld world)
    {
        position.Value += world.DeltaTime * velocity.Value;
    }
}
```

Two requirements apply:

- **The method must be `static`** because the generated job runs without a system instance.
- **Use `in ConcurrentWorld` (not `WorldAccessor`)** for world operations inside the job body (`DeltaTime`, structural changes, deferred set operations).

When the `[WrapAsJob]` method is named `Execute`, Trecs schedules it automatically each frame. [`[PassThroughArgument]`](../core/systems.md#passthroughargument) forwards unmanaged configuration values from `Execute()` into the job.

## Manual job structs

For finer control over job fields, query filters, or explicit scheduling, declare a `partial struct` with `[ForEachEntity]` on `Execute` (do not add `: IJob` or `: IJobFor` — source generation implements `IWorldJob` or `IWorldJobFor` automatically):

```csharp
public partial class ParticleJobSystem : ISystem
{
    [BurstCompile]
    partial struct MoveJob
    {
        public float DeltaTime;

        [ForEachEntity(typeof(SampleTags.Particle))]
        public readonly void Execute(in Velocity velocity, ref Position position)
        {
            position.Value += DeltaTime * velocity.Value;
        }
    }

    public void Execute()
    {
        new MoveJob { DeltaTime = World.DeltaTime }.ScheduleParallel(World);
    }
}
```

`[ForEachEntity]` is not required. You can write a custom job struct with `public void Execute()` (single-run, `IWorldJob`) or `public void Execute(int index)` (parallel, `IWorldJobFor`) and auto-wire Trecs buffers, lookups, or sets via `[FromWorld]`. Because Trecs uses its own `IWorldJob` / `IWorldJobFor` interfaces, schedule Trecs jobs through the generated `Schedule`, `ScheduleParallel`, and `Run` methods rather than Unity's `IJob` extensions. See [Advanced Job Features](../advanced/advanced-jobs.md).

### Batch size

Generated `ScheduleParallel` methods size batches automatically using `JobsUtil.ChooseBatchSize(count)` (roughly four batches per worker thread, with a floor of 32). For uneven or heavy per-entity work, pass a smaller trailing `innerloopBatchCount`; for trivial loops, pass a larger one:

```csharp
new RaycastJob().ScheduleParallel(World, extraDeps: default, innerloopBatchCount: 4);
```

Passing `0` (the default) uses automatic sizing. Deferred-count jobs (`NativeList` or `int*` length) require an explicit batch size because the count is unknown at schedule time — see [Advanced Job Features](../advanced/advanced-jobs.md#deferred-iteration-counts).

### Synchronous execution with `Run`

Planned Trecs jobs also generate a `Run(...)` method that waits for conflicting jobs and executes synchronously on the main thread (in Burst if the job is Burst-compiled, or in C# otherwise):

```csharp
new MoveJob { DeltaTime = World.DeltaTime }.Run(World);
```

`Run` omits scheduling-only parameters (`extraDeps`, `innerloopBatchCount`, and deferred counts). Jobs that cannot be planned in native code — those using sets (`JobSetRead`, `SetCommandBuffer`, `JobSetIndices`), `<Aspect>.NativeFactory`, `[FromWorld]` single-entity `ComponentRead`/`ComponentWrite`, `[FromSingleEntity]` aspects, or `SparseQueryBuilder` — do not generate `Run` (and iteration-job `Run` is disabled when `TRECS_IS_PROFILING` is defined).

## Systems in Burst

A `partial struct` system marked `[RunInBurst]` runs its `Execute`, `OnReady`, `OnShutdown`, and frame event hooks directly in Burst, eliminating managed-to-native overhead when scheduling jobs or driving main-thread Burst logic:

```csharp
// From Sample 07 — Feeding Frenzy
[RunInBurst]
public partial struct IdleBobSystem : ISystem
{
    const float GoldenRatio = 1.61803f;

    [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
    [WrapAsJob]
    static void Execute(in Fish fish, EntityHandle handle, in ConcurrentWorld world)
    {
        float phaseOffset = handle.Id * GoldenRatio;
        float y = 0.3f * fish.UniformScale * math.sin(3f * world.ElapsedTime + phaseOffset);
        var pos = fish.SimPosition;
        pos.y = y;
        fish.SimPosition = pos;
    }

    partial struct Fish : IAspect, IRead<UniformScale>, IWrite<SimPosition> { }
}
```

Key rules for `partial struct` systems:

- **Type constraints (`TRECS133`):** A struct system cannot be nested inside another type and cannot be generic (whether or not Burst is enabled). When any lifecycle method or hook runs in Burst, all instance fields on the struct must be unmanaged.
- **Full main-thread Burst surface on `World`:** Inside a struct system, `World` is a `WorldAccessor` struct. From Burst it can schedule jobs, iterate queries and sets, read time, read/write components (including globals), add/remove/tag entities, draw from `World.Rng` (`ref var rng = ref World.Rng`), pause/enable systems, allocate/dispose native heap collections, and track external jobs. Calling a C#-only member (such as `Events`, `Submit`, `WorldInfo`, `BlobCache`, or `KickJobs`) inside a Burst method fails Burst compilation — mark that method `[RunInBurst(false)]` if it needs managed APIs.
- **`[ForEachEntity]` methods must be `static` (`TRECS133`):** Struct systems support `static` `[WrapAsJob]` methods and `static` `[OnAdded]`/`[OnRemoved]` callbacks, not instance main-thread `[ForEachEntity]` loops. `[WrapAsJob]` methods on a struct system cannot iterate a set or accept set types, `NativeFactory`, or `[FromSingleEntity]` aspects — use a manual job struct for those.
- **Value copy on registration:** The world stores a copy of the struct you pass to `AddSystem`. Share mutable state with other systems through components or native containers rather than struct fields.

## Burst helper methods in a class system { #burst-work-in-a-system }

A `partial class` system runs `Execute()` in C#, where it can interact with managed objects and Unity APIs while delegating hot loops to `[BurstCompile]` static helper methods:

```csharp
public partial class LabelSystem : ISystem
{
    public void Execute()
    {
        var labels = LabelApi.GetLabels();  // managed
        Gather(World, out var positions);   // Burst direct call
        labels.Show(positions);             // managed
    }

    [BurstCompile]
    static void Gather(in WorldAccessor world, out NativeArray<float3> positions) { /* ... */ }
}
```

- Placing `[BurstCompile]` on a `static` helper method that Trecs does not invoke turns calls to it into Burst direct calls (Trecs stamps `[BurstCompile]` on the generated partial class automatically).
- Burst direct calls accept primitives, pointers, and `ref` / `in` / `out` parameters. They cannot take or return structs by value, or accept structs containing a `bool` field at any depth (`BC1063`).

## Checks, exceptions, and profiling in Burst

- Trecs code executing in Burst makes no managed C# calls.
- Safety checks and `TrecsAssert` compile in only when `ENABLE_UNITY_COLLECTIONS_CHECKS` (Unity Editor) or `UNITY_DOTS_DEBUG` (opt-in player define) is set, and Burst strips them when Burst safety checks are off.
- Failed checks throw `InvalidOperationException` directly in both C# and Burst (with the diagnostic message included). In the Editor, a Burst exception propagates back to C#; in a player build, an unhandled exception thrown in Burst terminates the process.
- Define `TRECS_IS_PROFILING` to compile in per-worker job timing markers (note that `TRECS_IS_PROFILING` disables planned Burst job scheduling and iteration-job `Run` so timing hooks can wrap each group).

## Per-iteration `EntityHandle`

A `[ForEachEntity]` job method (`[WrapAsJob]` or manual job struct) can take an `EntityHandle` parameter alongside its components:

```csharp
[ForEachEntity(typeof(SampleTags.Particle))]
[WrapAsJob]
static void Cull(ref Lifetime lifetime, EntityHandle handle, in ConcurrentWorld world)
{
    if (lifetime.Remaining <= 0)
        handle.Remove(world);
}
```

The source generator wires up the group's `EntityHandleBuffer` automatically. Entity-targeted structural methods (`Remove`, `SetTag<T>`, `UnsetTag<T>`) take `in ConcurrentWorld` — the same signature works on both the main thread (via implicit conversion from `WorldAccessor`) and inside jobs.

## `ConcurrentWorld`

`ConcurrentWorld` is the thread-safe, Burst-compatible counterpart to `WorldAccessor`. Obtain one via `world.ToConcurrent()` (or accept `in ConcurrentWorld world` in a `[WrapAsJob]` method or `[FromWorld]` job field). World-level job operations (`AddEntity`, `Set<T>()`, time/frame properties) live on `ConcurrentWorld`; entity-targeted operations (`Remove`, `SetTag<T>`, `UnsetTag<T>`) live on `EntityHandle` and `EntityIndex`:

```csharp
// Inside a parallel job:
world.AddEntity<GameTags.Bullet>(sortKey: (uint)index)
    .Set(new Position(pos));

entityHandle.Remove(world);
entityHandle.SetTag<BallTags.Resting>(world);   // turn tag on or switch variant
entityHandle.UnsetTag<BallTags.Active>(world);  // clear tag in a presence/absence dimension
```

!!! warning
    `WorldAccessor` is **main-thread only** (check `.IsCreated` instead of `!= null`). Inside parallel jobs, always use `ConcurrentWorld` and the job-safe read/write access types (`ComponentBufferRead<T>`, `ComponentLookupRead<T>`, etc.) — see [Advanced Job Features](../advanced/advanced-jobs.md).

For deeper coverage — `[FromWorld]` auto-wiring, component-scoped lookups, job set operations, deferred iteration counts, external job tracking, and job kicks (`KickJobs` / `SetJobKickInterval`) — see [Advanced Job Features](../advanced/advanced-jobs.md). For parallel query patterns, see [Queries & Iteration](../data-access/queries-and-iteration.md).
