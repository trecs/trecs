# Advanced Job Features

This page covers advanced job APIs for manual job scheduling and low-level component access. For basics of `[WrapAsJob]` and manual job structs, see [Jobs & Burst](../performance/jobs-and-burst.md).

## FromWorld — Auto-Wiring Job Fields

`[FromWorld]` marks fields on a job struct to be auto-populated from the world before scheduling:

```csharp
[BurstCompile]
partial struct MyJob : IJobFor
{
    [FromWorld(typeof(GameTags.Player))]
    public NativeComponentBufferRead<Position> Positions;

    [FromWorld(typeof(GameTags.Player))]
    public NativeComponentBufferWrite<Velocity> Velocities;

    [FromWorld]
    public NativeWorldAccessor NativeWorld;

    public void Execute(int index)
    {
        Velocities[index].Value += new float3(0, -9.8f, 0) * NativeWorld.DeltaTime;
    }
}
```

### Supported field types

| Field Type | Purpose | Requires Tag? |
|-----------|---------|---------------|
| `NativeComponentBufferRead<T>` | Read-only component buffer for a group | Yes |
| `NativeComponentBufferWrite<T>` | Writable component buffer for a group | Yes |
| `NativeComponentLookupRead<T>` | Read-only lookup across multiple groups | Yes |
| `NativeComponentLookupWrite<T>` | Writable lookup across multiple groups | Yes |
| `NativeSetRead<TSet>` | Read-only set access | No |
| `NativeSetCommandBuffer<TSet>` | Writable set access (deferred until job completion) | No |
| `NativeEntitySetIndices<TSet>` | Per-group entity indices of a set | Yes |
| `NativeWorldAccessor` | Job-safe world operations | No |
| `GroupIndex` | Runtime handle for the resolved group | Yes |

### Tag resolution

Fields that require a tag scope (buffers, lookups, `GroupIndex`, `NativeEntitySetIndices`) can get their tags two ways:

- **Inline** — pass tag types to the attribute constructor: `[FromWorld(typeof(GameTags.Player))]`, or use the named properties `Tag`/`Tags` for the same effect. The tags are baked into the generated code. When an inline tag is present, the generated schedule method still accepts an optional `TagSet?` parameter for that field, allowing the caller to combine extra tags (e.g., a partition tag) at schedule time.
- **At schedule time** — omit the tag entirely, and the generated `ScheduleParallel` includes a mandatory `TagSet` parameter the caller must provide:

```csharp
[BurstCompile]
partial struct FlexibleJob : IJobFor
{
    [FromWorld]  // No inline tag — becomes a schedule parameter
    public NativeComponentBufferWrite<Position> Positions;

    public void Execute(int index) { ... }
}

// Caller provides the tag at schedule time
new FlexibleJob().ScheduleParallel(accessor, TagSet<GameTags.Player>.Value);
```

Useful when the tag set is not known until runtime, or when reusing the same job struct for multiple tag scopes. `ScheduleParallel` gets one `TagSet` parameter per `[FromWorld]` field that lacks an inline tag.

- **By component** — lookups only: `[FromWorld(MatchByComponents = true)]` scopes a `NativeComponentLookupRead/Write` to every group that holds its component. It has no tags and no schedule parameter. Use it when no tag would narrow the lookup:

```csharp
[FromWorld(MatchByComponents = true)]
public NativeComponentLookupRead<Health> Healths;
```

A lookup finds an entity's group by a linear scan over its groups, and it adds a job dependency for each group. Keep a tag when the component is on more groups than the job reads.

Fields that do not require tags (`NativeSetRead`, `NativeSetCommandBuffer`, `NativeWorldAccessor`) are populated automatically and never generate schedule parameters.

## Native component access

### Buffers — Single Group

For iterating all entities in one group:

```csharp
NativeComponentBufferRead<Position> positions;   // Read-only
NativeComponentBufferWrite<Velocity> velocities;  // Read-write

// Access by index
ref readonly Position pos = ref positions[i];
ref Velocity vel = ref velocities[i];
```

### Lookups — Cross-Group

For accessing components on arbitrary entities across groups. Lookups are wired into the job struct via `[FromWorld]` and resolve across all groups matching the tag set. Prefer the higher-level `<Aspect>.NativeFactory` pattern (see [Aspects](../data-access/aspects.md)) when working with multiple components, but direct lookups are useful for single-component access:

```csharp
[FromWorld(typeof(GameTags.Fish))]
NativeComponentLookupRead<Position> posLookup;

[FromWorld(typeof(GameTags.Fish))]
NativeComponentLookupWrite<Velocity> velLookup;

// Read by EntityIndex (throws if the entity's group is not in the lookup)
ref readonly Position pos = ref posLookup[entityIndex];

// Safe access — returns false if the entity's group is not in the lookup
if (posLookup.TryGet(entityIndex, out Position p)) { /* use p */ }

// Check existence without reading
if (posLookup.Exists(entityIndex)) { /* ... */ }

// Write by EntityIndex
velLookup[entityIndex] = new Velocity { Value = float3.zero };
```

A `[ForEachEntity]` job runs one Unity job per group, and lookups do not order these jobs. The rules span the whole schedule: two entities must not write the same target through a lookup, and an entity must not read through a lookup a component that another entity of the same schedule writes, by lookup or by iteration. Trecs and Unity's safety checks do not detect a violation.

## Native set operations

Sets can be read and modified from jobs:

```csharp
[FromWorld]
NativeSetRead<HighlightedParticle> highlightedRead;

[FromWorld]
NativeSetCommandBuffer<HighlightedParticle> highlightedWrite;

// Modify (queued, applied after the writer's SetFlushJob — same frame, before any
// reader job that depends on the set)
highlightedWrite.Add(handle, world);
highlightedWrite.Remove(handle, world);
highlightedWrite.Clear();   // Order-insensitive: wins over any Add/Remove in this writer cycle.

// Read-side iteration is via TryGetGroupEntry on a per-group basis.
```

## Deferred iteration counts

When the number of iterations is only known to a job scheduled earlier in the same frame — a container sized from a count a preceding job produced — declare `Unity.Jobs.IJobParallelForDefer` on the job struct. The generator stops adding a job interface of its own (yours is the interface) and emits schedule overloads that take the count indirectly instead of as an `int`:

```csharp
[BurstCompile]
partial struct BroadphaseJob : IJobParallelForDefer
{
    // Filled with unique handles by an earlier job: its length is not known when this one is scheduled.
    [ReadOnly] public NativeList<EntityHandle> Bodies;

    // Each index writes only its own entity's state, so the parallel-for range check is
    // not the right check here.
    [NativeDisableParallelForRestriction]
    [FromWorld(Tag = typeof(GameTags.Body))]
    NativeComponentLookupWrite<CollisionState> _states;

    [FromWorld] NativeWorldAccessor _world;

    public void Execute(int index)
    {
        var entityIndex = Bodies[index].ToIndex(_world);
        ref var state = ref _states[entityIndex];
        state.Overlaps = 0;
    }
}
```

Both `[FromWorld]` fields are populated by the generated overload, exactly as on the non-deferred path — scheduling through Unity's `IJobParallelForDeferExtensions` instead leaves them at `default` and the scheduler unaware of the write (TRECS070).

```csharp
var job = new BroadphaseJob { Bodies = bodies };

// NativeList form — count is the list's length when the job starts
var listHandle = job.ScheduleParallel(world, bodies, batchSize, deps);

// Raw pointer form — count is read when the job starts. Here an earlier job writes it into a
// NativeReference<int>; GetUnsafePtr is in Unity.Collections.LowLevel.Unsafe and needs an unsafe context.
var pointerHandle = job.ScheduleParallel(world, (int*)bodyCount.GetUnsafePtr(), batchSize, deps);
```

Two differences from the non-deferred path:

- **The batch size is required, not optional.** Elsewhere it defaults to `JobsUtil.ChooseBatchSize(count)`, which needs a count nobody has yet.
- **The `int*` overload is only emitted when the consuming assembly allows unsafe code.** The `NativeList` overload is always emitted.

`IJobParallelForDefer` is rejected on a `[ForEachEntity]` job (TRECS072) — an iteration job's count comes from the query the generator resolves at schedule time, so there is nothing to defer.

## External job tracking

When a job is scheduled manually without the Trecs source generator (e.g., a third-party job or custom scheduling pattern), register it with the world so the [dependency tracker](../performance/dependency-tracking.md) knows about it, via `TrackExternalJob` on the system's `WorldAccessor`:

```csharp
JobHandle handle = myJob.Schedule(count, batchSize);

accessor.TrackExternalJob(handle)
    .Writes<Position>(TagSet<GameTags.Player>.Value)
    .Reads<Velocity>(TagSet<GameTags.Player>.Value);
```

To force-complete tracked jobs before main-thread access:

```csharp
accessor.SyncMainThread<Position>(group);
```

Note that this is a very low-level operation that shouldn't be necessary in most cases.

## When scheduled jobs start

Unity batches scheduled jobs. The workers start them at a kick (`JobHandle.ScheduleBatchedJobs`), or when the main thread waits on a job. Trecs kicks at the end of each system group, and after the first system that ends 0.5 ms or more after the last kick. A kick after every system is slower: most systems schedule one short job, and each kick costs main-thread time.

A system that schedules heavy jobs can start them at once:

```csharp
public void Execute()
{
    new HeavyJob().ScheduleParallel(World);
    World.KickJobs();
}
```

Place a kick from a measurement, not by default. It pays when the workers would otherwise sit idle while later systems use the main thread.

`World.SetJobKickInterval(seconds)` changes the interval. Zero kicks after every system. A negative value turns the interval kick off, and jobs then start only at `KickJobs` calls, main-thread waits and group ends.

## Thread-safety cheat sheet

| Operation | Main thread | Jobs |
|-----------|-------------|------|
| Read a single component | `handle.Component<T>(world).Read` | `NativeComponentRead<T>` (single entity), `NativeComponentBufferRead<T>` (one group), `NativeComponentLookupRead<T>` (across groups) |
| Write a single component | `handle.Component<T>(world).Write` | `NativeComponentWrite<T>`, `NativeComponentBufferWrite<T>`, `NativeComponentLookupWrite<T>` |
| Add / remove / partition-transition entity | `world.AddEntity<T>()` / `handle.Remove(world)` / `handle.SetTag<T>(world)` / `handle.UnsetTag<T>(world)` | `NativeWorldAccessor` (queued until next submission; `AddEntity` takes a `sortKey` for deterministic ordering) |
| Read a set | `world.Set<T>().Read` | `NativeSetRead<T>` |
| Mutate a set | `world.Set<T>().Write` | `NativeSetCommandBuffer<T>` (deferred; flushed by a `SetFlushJob` after the writer job completes) |

## See also

- [Sample 05 — Job System](../samples/05-job-system.md): the basic `[WrapAsJob]` pattern with structural changes.
- [Sample 07 — Feeding Frenzy](../samples/07-feeding-frenzy.md): multiple iteration styles compared side by side, all using jobs.
