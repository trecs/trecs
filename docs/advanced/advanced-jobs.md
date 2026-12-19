# Advanced Job Features

This page covers manual job structs, `[FromWorld]` auto-wiring, cross-group lookups, deferred iteration counts, external job tracking, and job kicks. For `[WrapAsJob]`, `[RunInBurst]`, and struct systems, see [Jobs & Burst](../performance/jobs-and-burst.md).

## Auto-wiring job fields with `[FromWorld]` { #fromworld-auto-wiring-job-fields }

Declare a `partial struct` with `public void Execute()` (single-run) or `public void Execute(int index)` (parallel) and mark fields with `[FromWorld]` so the source generator populates them and wires dependency tracking automatically. Do not add `: IJob` or `: IJobFor` — source generation implements `IWorldJob` or `IWorldJobFor` for you.

In parallel jobs (`Execute(int)` or `[ForEachEntity]`), writable `[FromWorld]` buffers and lookups must also carry `[NativeDisableParallelForRestriction]` (`TRECS079`):

```csharp
[BurstCompile]
public partial struct ApplyGravityJob
{
    [FromWorld(typeof(GameTags.Player))]
    public ComponentBufferRead<Position> Positions;

    [FromWorld(typeof(GameTags.Player))]
    [NativeDisableParallelForRestriction]
    public ComponentBufferWrite<Velocity> Velocities;

    [FromWorld]
    public ConcurrentWorld World;

    public void Execute(int index)
    {
        Velocities[index].Value += new float3(0, -9.8f, 0) * World.DeltaTime;
    }
}
```

### Supported `[FromWorld]` field types

| Field type | Purpose | Tag / scope source |
|-----------|---------|--------------------|
| `ComponentBufferRead<T>` | Read-only component buffer for one group | Tag (inline or schedule-time) |
| `ComponentBufferWrite<T>` | Writable component buffer for one group (`[NativeDisableParallelForRestriction]` in parallel jobs) | Tag (inline or schedule-time) |
| `ComponentLookupRead<T>` | Read-only lookup across multiple groups | Tag or `MatchByComponents = true` |
| `ComponentLookupWrite<T>` | Writable lookup across multiple groups (`[NativeDisableParallelForRestriction]` in parallel jobs) | Tag or `MatchByComponents = true` |
| `ComponentRead<T>` / `ComponentWrite<T>` | Single-entity component access | `EntityIndex` schedule parameter |
| `<Aspect>.NativeFactory` | Multi-component aspect lookup factory across groups | Tag (inline or schedule-time) |
| `EntityHandleBuffer` | Group's `EntityHandle` buffer | Tag (inline or schedule-time) |
| `JobSetRead<TSet>` | Read-only set membership | None |
| `SetCommandBuffer<TSet>` | Deferred set mutations (flushed after job completion) | None |
| `JobSetIndices<TSet>` | Per-group entity indices of a set | Tag (inline or schedule-time) |
| `ConcurrentWorld` | Thread-safe world handle | None |
| `GroupIndex` | Runtime handle for the resolved group | Tag (inline or schedule-time) |

`[FromSingleEntity]` and `[FromGlobalEntity]` are also supported directly on `ComponentRead<T>` / `ComponentWrite<T>` fields of job structs.

### Tag resolution

Tag-scoped `[FromWorld]` fields can specify their scope in three ways:

- **Inline** — pass tags directly in the attribute (`[FromWorld(typeof(GameTags.Player))]`, generic `[FromWorld<GameTags.Player>]`, or named `Tag`/`Tags`). The generated schedule method also accepts an optional `TagSet?` parameter to append extra partition tags at schedule time.
- **At schedule time** — omit tags on `[FromWorld]`, and the generated `ScheduleParallel` adds a required `TagSet` parameter for that field:

```csharp
[BurstCompile]
public partial struct LiftPositionsJob
{
    [FromWorld]  // No inline tag — becomes a schedule parameter
    [NativeDisableParallelForRestriction]
    public ComponentBufferWrite<Position> Positions;

    public void Execute(int index)
    {
        Positions[index].Value.y += 1f;
    }
}

// Caller supplies count and tag set at schedule time
new LiftPositionsJob().ScheduleParallel(
    accessor,
    count,
    TagSet<GameTags.Player>.Value);
```

- **By component (lookups only)** — set `[FromWorld(MatchByComponents = true)]` on `ComponentLookupRead<T>` or `ComponentLookupWrite<T>` to cover every group that holds `T` with no tags and no schedule-time `TagSet` (`TRECS085` rejects it on other field kinds or combined with tags):

```csharp
[FromWorld(MatchByComponents = true)]
public ComponentLookupRead<Health> Healths;
```

Because each matched group with live entities contributes a dependency edge, prefer an explicit tag when `T` appears on more groups than the job actually accesses.

Fields that do not require tags (`JobSetRead`, `SetCommandBuffer`, `ConcurrentWorld`) are wired automatically with no schedule parameter.

## Component buffers and lookups

### Buffers (single group)

Use `ComponentBufferRead<T>` and `ComponentBufferWrite<T>` when iterating a single group sequentially:

```csharp
ComponentBufferRead<Position> positions;
ComponentBufferWrite<Velocity> velocities;

ref readonly Position pos = ref positions[i];
ref Velocity vel = ref velocities[i];
```

### Lookups (cross-group)

Use `ComponentLookupRead<T>` and `ComponentLookupWrite<T>` when accessing arbitrary entities across groups by `EntityIndex`. Lookups read directly from the world's live component table — they are not `IDisposable`, require no per-schedule gather, and throw `IndexOutOfRangeException` on out-of-bounds indices. For multi-component access, prefer `<Aspect>.NativeFactory` (see [Aspects](../data-access/aspects.md)).

```csharp
[FromWorld(MatchByComponents = true)]
public ComponentLookupRead<Position> Positions;

[FromWorld(MatchByComponents = true)]
[NativeDisableParallelForRestriction]
public ComponentLookupWrite<Velocity> Velocities;

// Direct read (throws if the entity's group is not in the lookup)
ref readonly Position pos = ref Positions[entityIndex];

// Safe membership check before indexing (zero-copy)
if (Positions.Exists(entityIndex))
{
    ref readonly Position targetPos = ref Positions[entityIndex];
    Velocities[entityIndex] = new Velocity(float3.zero);
}
```

#### Parallel group execution with lookups

A `[ForEachEntity]` schedule dispatches one Unity job per matched group. `[FromWorld]` lookup dependencies are combined once before the group loop and tracked once afterward under all group jobs, so group jobs run **concurrently** rather than serializing against each other on lookups.

As a result, non-aliasing rules span the entire schedule across all matched groups:

- Two entities in the same schedule (even in different groups) must not write the same target through a lookup.
- An entity must not read through a lookup a component written by another entity in the same schedule (either via lookup or via iteration).
- Non-Trecs Unity containers written by such a multi-group job require `[NativeDisableContainerSafetyRestriction]`, because group jobs execute concurrently.

Neither Trecs nor Unity's safety system detects cross-entity aliasing through lookups.

## Set operations in jobs

Jobs can read set membership with `JobSetRead<TSet>` and queue mutations with `SetCommandBuffer<TSet>`:

```csharp
[FromWorld]
public JobSetRead<HighlightedParticle> HighlightedRead;

[FromWorld]
public SetCommandBuffer<HighlightedParticle> HighlightedWrite;

// Queued mutations — flushed by a SetFlushJob after this writer completes
HighlightedWrite.Add(handle, world);      // or Add(entityIndex)
HighlightedWrite.Remove(handle, world);   // or Remove(entityIndex)
HighlightedWrite.Clear();                 // order-insensitive; clears prior adds/removes in this cycle

// Read-side membership test
bool isHighlighted = HighlightedRead.Contains(entityIndex);
```

## Deferred iteration counts

When the iteration count is computed by an earlier job in the same frame, every custom parallel job (`public void Execute(int index)`) automatically provides deferred-count `ScheduleParallel` overloads taking either a `NativeList<T>` (iterating its runtime length) or an `int*` (in assemblies allowing unsafe code):

```csharp
var job = new BroadphaseJob { Bodies = bodies };

// NativeList form — uses bodies.Length when the job starts
var listHandle = job.ScheduleParallel(world, bodies, batchSize, deps);

// Pointer form — reads *countPtr when the job starts (requires unsafe context)
var pointerHandle = job.ScheduleParallel(world, (int*)bodyCount.GetUnsafePtr(), batchSize, deps);
```

Two rules apply to deferred-count overloads:

- **`innerloopBatchCount` is required** because the count is not known at schedule time for automatic batch sizing.
- **Only custom parallel jobs get deferred-count overloads** — `[ForEachEntity]` jobs derive their count from the query. (Unity's `IJobParallelForDefer` interface is not needed and has no effect on Trecs jobs.)

## External job tracking

When you schedule a standard Unity job manually (outside Trecs source generation), register its `JobHandle` with `WorldAccessor.TrackExternalJob` so the [dependency tracker](../performance/dependency-tracking.md) coordinates it with Trecs systems and jobs:

```csharp
JobHandle handle = myJob.Schedule(count, batchSize);

accessor.TrackExternalJob(handle)
    .Writes<Position>(TagSet<GameTags.Player>.Value)
    .Reads<Velocity>(TagSet<GameTags.Player>.Value)
    .WritesGlobal<NavMesh>();
```

`TrackExternalJob` works in both C# and Burst struct systems, supporting `Reads`/`Writes` by `TagSet` or `GroupIndex` as well as `ReadsGlobal<T>` and `WritesGlobal<T>`.

To force-complete tracked jobs for a component before raw main-thread access (rarely needed in normal code):

```csharp
accessor.SyncMainThread<Position>(group);
```

## Controlling when scheduled jobs start (job kicks)

Unity batches scheduled jobs until `JobHandle.ScheduleBatchedJobs()` (a "kick") is called or the main thread waits on a job. Trecs automatically kicks at the end of each [update phase](../core/systems.md#phase-diagram) and whenever a system finishes at least 0.5 ms after the previous kick, avoiding the overhead of kicking after every tiny system.

If a system schedules heavy parallel work before long main-thread systems run, flush workers immediately via `WorldAccessor.KickJobs()` (C# only):

```csharp
public void Execute()
{
    new HeavyJob().ScheduleParallel(World);
    World.KickJobs();
}
```

Use `KickJobs()` only when profiling shows worker threads sitting idle. To change the automatic interval globally, call `world.SetJobKickInterval(seconds)` on the `World` instance (not `WorldAccessor`): `0` kicks after every system, and a negative value disables interval kicks so jobs flush only on `KickJobs()`, main-thread waits, and phase ends.

## Thread-safety cheat sheet

| Operation | Main thread (`WorldAccessor`) | Jobs (`ConcurrentWorld` / `[FromWorld]`) |
|-----------|-------------------------------|------------------------------------------|
| Read a single component | `handle.Component<T>(world).Read` | `ComponentRead<T>` (single entity), `ComponentBufferRead<T>` (group), `ComponentLookupRead<T>` (cross-group) |
| Write a single component | `handle.Component<T>(world).Write` | `ComponentWrite<T>`, `ComponentBufferWrite<T>`, `ComponentLookupWrite<T>` |
| Add, remove, or move entity | `world.AddEntity<T>()` / `handle.Remove(world)` / `handle.SetTag<T>(world)` / `handle.UnsetTag<T>(world)` | `ConcurrentWorld.AddEntity<T>(sortKey)` and `handle.Remove(world)` / `SetTag` / `UnsetTag` (queued until submission) |
| Read a set | `world.Set<T>().Read` | `JobSetRead<T>` |
| Mutate a set | `world.Set<T>().Write` (or `DeferredAdd`/`Remove`/`Clear`) | `SetCommandBuffer<T>` (or `world.Set<T>().DeferredAdd`/`Remove`/`Clear`) |

## See also

- [Sample 05 — Job System](../samples/05-job-system.md): `[WrapAsJob]` and manual `SpawnParticleJob` compared side by side.
- [Sample 07 — Feeding Frenzy](../samples/07-feeding-frenzy.md): `[RunInBurst]` struct and class systems with `[WrapAsJob]` jobs.
