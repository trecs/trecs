# Jobs & Burst

Trecs integrates with [Unity's job system and Burst compiler](https://docs.unity3d.com/Packages/com.unity.burst@latest) for parallel, high-performance entity processing. You can write job structs by hand — Trecs's source generator handles the scheduling boilerplate (`ScheduleParallel`, [dependency tracking](dependency-tracking.md), field auto-wiring). For the simplest cases, the generator emits the entire job struct from a single annotated method.

Burst is opt-in, as in Unity. A hand-written job runs in Burst when its struct has `[BurstCompile]`. For the code that Trecs generates an entry point for, use `[RunInBurst]`:

- On a system, it puts in Burst the generated jobs, the static entity callbacks and, in a struct, `Execute`, `OnReady` and `OnShutdown`. On a Trecs job struct, it puts the job in Burst.
- On one of these methods, it overrides the system. `[RunInBurst(false)]` keeps the method in C#.
- It takes the options of `[BurstCompile]`, such as `FloatMode`. Trecs writes `[BurstCompile]` with them where Burst needs it.
- A static method of a system that Trecs does not call takes `[BurstCompile]`, not `[RunInBurst]` (TRECS134). See [Burst work in a system](#burst-work-in-a-system).
- Trecs refuses `[BurstCompile]` on the methods that Trecs calls: entity callbacks, `[WrapAsJob]` methods and the hooks (TRECS134). `[BurstCompile]` on the system type works as `[RunInBurst]` does.

An assembly can put all of this in Burst by default:

```csharp
[assembly: TrecsSourceGenSettings(BurstByDefault = true)]
```

Then the code runs in C# only where it says `[RunInBurst(false)]`. A Trecs job struct that already has `[BurstCompile]` keeps it.

## `[WrapAsJob]` — the simplest approach

Mark a `static` `[ForEachEntity]` method with `[WrapAsJob]` and Trecs generates a parallel job for you. `[RunInBurst]` on the system puts it in Burst:

```csharp
[RunInBurst]
public partial class ParticleMoveSystem : ISystem
{
    [ForEachEntity(typeof(SampleTags.Particle))]
    [WrapAsJob]
    static void Execute(
        in Velocity velocity,
        ref Position position,
        in NativeWorldAccessor world)
    {
        position.Value += world.DeltaTime * velocity.Value;
    }
}
```

Two requirements:

- **`static`** — the generated job calls your method directly, with no system instance, so it must be `static`.
- **Use `NativeWorldAccessor`, not `WorldAccessor`** for any world-level operations (`DeltaTime`, structural changes, set ops) inside the body.

Trecs schedules the job instead of calling your `Execute()` method directly.

[`[PassThroughArgument]`](../core/systems.md#passthroughargument) is supported here too and forwards the data to the generated job.

## Manual job structs

To define a custom job struct instead of using `[WrapAsJob]`, put `[ForEachEntity]` on the job's `Execute` method — Trecs generates a `ScheduleParallel` for it the same way:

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

`[ForEachEntity]` is **not** required. You can write an entirely hand-rolled `IJobFor` / `IJobParallelFor` and still pass Trecs data into it. See [Advanced Job Features](../advanced/advanced-jobs.md).

### Batch size

By default every generated `ScheduleParallel` sizes its batches with `JobsUtil.ChooseBatchSize(count)` — roughly four batches per Unity job worker, floored at 32. That balances work-stealing headroom against per-batch dispatch overhead for a *typical* body, which is the one thing the generator cannot know about yours. A job whose per-entity work is heavy and uneven wants smaller batches; one that does almost nothing per entity wants larger. Override with the trailing `innerloopBatchCount` argument:

```csharp
new RaycastJob().ScheduleParallel(World, extraDeps: default, innerloopBatchCount: 4);
```

`0` (the default) means "choose for me". Deferred-count jobs have no default and take the batch size as a required argument — see [Advanced Job Features](../advanced/advanced-jobs.md).

### Running a job at once

`Run` takes the same arguments as the schedule call, waits for the jobs it depends on, and does the work on the main thread, in Burst:

```csharp
new MoveJob { DeltaTime = World.DeltaTime }.Run(World);
```

## Systems in Burst

A system that is a `partial struct` with `[RunInBurst]` runs its `Execute`, `OnReady` and `OnShutdown` in Burst. This suits a system that schedules jobs:

```csharp
[RunInBurst]
public partial struct ParticleJobSystem : ISystem
{
    readonly float _speed;

    public ParticleJobSystem(float speed) : this() => _speed = speed;

    public void Execute()
    {
        new MoveJob { DeltaTime = World.DeltaTime * _speed }.ScheduleParallel(World);
    }
}
```

- When one of these runs in Burst, its fields must be unmanaged. It cannot be nested or generic (TRECS133). In C#, it runs with the same `SystemWorld`.
- `World` is a `SystemWorld`. It schedules jobs, iterates queries and sets, gives the time, reads and writes components, removes entities, draws from the `Rng`, reads and writes sets, pauses and enables systems, and allocates heap collections. `World.ToNative()` gives the `NativeWorldAccessor` for the rest. `World.Accessor` gives the `WorldAccessor`, in C# only: put `[RunInBurst(false)]` on a method that needs it.
- Its `[ForEachEntity]` methods are `static`: a `[WrapAsJob]` method, or an [entity callback](../entity-management/entity-events.md). A `[WrapAsJob]` method in a struct cannot iterate a set or take a set or a `[FromSingleEntity]` aspect (TRECS133). For those, write a job and `Run` or schedule it.
- The world keeps the system that you register as a copy. Other systems cannot read its state: share that through a container or a component.
- In the editor, an exception in Burst code reaches C#. In a build, it ends the program.

## Burst work in a system

The `Execute` of a class system runs in C#. It can use managed code, such as a managed object or a Unity API, and call Burst-compiled static methods:

```csharp
public partial class LabelSystem : ISystem
{
    public void Execute()
    {
        var labels = LabelApi.GetLabels();  // managed
        Gather(World, out var positions);   // Burst
        labels.Show(positions);             // managed
    }

    [BurstCompile]
    static void Gather(in SystemWorld world, out NativeArray<float3> positions) { /* ... */ }
}
```

- `[BurstCompile]` on a static method that Trecs does not call makes calls to it Burst direct calls. Trecs puts `[BurstCompile]` on the generated part of the system, which Burst needs.
- A direct call takes primitives, pointers and `ref`, `in` or `out` arguments. It takes no struct by value, returns no struct, and takes no struct that has a `bool` field at any depth (BC1063).
- Trecs code in Burst calls no C#. A failed check throws in Burst: the details go to the console as an error, and the exception has a fixed message. Checks compile in only where `ENABLE_UNITY_COLLECTIONS_CHECKS` (the editor) or `UNITY_DOTS_DEBUG` is defined, and Burst drops them when its safety checks are off. In a player, a throw in Burst stops the application.

## Per-iteration `EntityHandle`

A `[ForEachEntity]` callback inside a job can take an `EntityHandle` parameter alongside its components — works in both `[WrapAsJob]` and manual job structs:

```csharp
[ForEachEntity(typeof(SampleTags.Particle))]
[WrapAsJob]
static void Cull(ref Lifetime lifetime, EntityHandle handle, in NativeWorldAccessor world)
{
    if (lifetime.Remaining <= 0)
        handle.Remove(world);
}
```

The handle is materialized per iteration from a component buffer the source generator wires up automatically. Inside jobs, entity-targeted ops go through `EntityHandle` taking a `NativeWorldAccessor` parameter — the same `handle.Op(accessor)` pattern as on the main thread (where the accessor is a `WorldAccessor` instead).

## `NativeWorldAccessor`

`NativeWorldAccessor` is the Burst-compatible counterpart to `WorldAccessor`. Get one with `world.ToNative()` (or take it as an `in NativeWorldAccessor` parameter — `[WrapAsJob]` auto-injects it). World-level operations (entity creation, set membership) live on `NativeWorldAccessor` directly; entity-targeted operations live on `EntityHandle` and take the native accessor as an argument:

```csharp
// In a job:
nativeWorld.AddEntity<GameTags.Bullet>(sortKey: (uint)index)
    .Set(new Position(pos));

entityHandle.Remove(nativeWorld);
entityHandle.SetTag<BallTags.Resting>(nativeWorld);     // partition transition (turn tag on / switch variant)
entityHandle.UnsetTag<BallTags.Active>(nativeWorld);    // partition transition (presence/absence dim only)
```

!!! warning
    `WorldAccessor` is **main-thread only**. Inside jobs always use `NativeWorldAccessor` and the native read/write types — see [Advanced Job Features](../advanced/advanced-jobs.md) for how to wire them via `[FromWorld]`.

For deeper coverage — `[FromWorld]` auto-wiring, cross-template lookup types, native set operations, `[GlobalIndex]`, external job-handle tracking — see [Advanced Job Features](../advanced/advanced-jobs.md). For the parallel iteration pattern itself, see [Queries & Iteration](../data-access/queries-and-iteration.md).
