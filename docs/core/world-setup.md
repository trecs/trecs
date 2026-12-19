# World Setup

Every Trecs application starts by building a `World` — the container that owns all entities and components and drives the per-frame system update.

## WorldBuilder

```csharp
var world = new WorldBuilder()
    .SetSettings(new WorldSettings
    {
        FixedTimeStep = 1f / 60f,
        RandomSeed = 42,
    })
    .AddTemplate(SampleTemplates.SpinnerEntity.Template)
    .AddSystem(new SpinnerSystem(rotationSpeed: 2f))
    .BuildAndInitialize();
```

### Builder methods

| Method | Description |
|--------|-------------|
| `SetDebugName(string)` | Human-readable name (appears in editor tooling) |
| `SetSettings(WorldSettings)` | Configure timing, determinism, debug options — see [WorldSettings](#worldsettings) |
| `AddTemplate(Template)` / `AddTemplates(...)` | Register entity [templates](templates.md). Each contributes one or more [groups](../advanced/groups-and-tagsets.md#groups). |
| `AddSet<T>()` | Register an [entity set](../entity-management/sets.md) |
| `AddBlobStore(IBlobStore)` | Register a blob store for [heap](../experimental/pointers.md) data. Optional — defaults to an in-memory store if omitted. |
| `SetBlobCacheSettings(...)` | Configure blob caching |
| `AddSystem(ISystem)` / `AddSystems(...)` | Register [systems](systems.md) |
| `AddSystemOrderConstraint(params Type[])` | Declare [system ordering](systems.md#system-ordering) |
| `RegisterSerializer(ISerializer)` / `RegisterSerializer<T>()` | Register a custom [serializer](../experimental/serialization.md) for save/load |
| `RegisterComponentArraySerializer<T>(...)` | Override per-component-array serialization |
| `SetPoolManager(ITrecsPoolManager)` | Custom pool manager for internal allocations |
| `Build()` | Build the world (returns `World`) |
| `BuildAndInitialize()` | Build and immediately initialize |

### Adding systems

Systems can be registered on the builder *or* on the world directly — both are equivalent:

```csharp
// On the builder
new WorldBuilder()
    .AddSystem(new PhysicsSystem())
    .AddSystem(new RenderSystem(gameObjectRegistry))
    .BuildAndInitialize();

// Or after Build() — useful when system constructors need a live World
var world = new WorldBuilder().Build();
world.AddSystem(new PhysicsSystem());
world.AddSystem(new RenderSystem(gameObjectRegistry));
world.Initialize();
```

Both registration approaches must happen before `Initialize()`. You can also register custom state sections with `world.AddStateSection(IWorldStateSection)` between `Build()` and `Initialize()` (see [Serialization](../experimental/serialization.md)), and tune the runner's job kick interval with `world.SetJobKickInterval(seconds)` (see [Advanced Job Features](../advanced/advanced-jobs.md#controlling-when-scheduled-jobs-start-job-kicks)).

## WorldSettings

```csharp
// Defaults shown for reference. Only set what you want to change.
var settings = new WorldSettings
{
    // Timing
    FixedTimeStep = 1f / 60f,
    MaxSecondsForFixedUpdatePerFrame = 1f / 3f, // Cap on fixed-update time per frame; null = uncapped

    // Determinism
    RandomSeed = null,                          // ulong? — null seeds from System.Environment.TickCount

    // Startup
    StartPaused = false,

    // Debug warnings
    WarnOnFixedUpdateFallingBehind = true,
    WarnOnJobSyncPoints = false,
    WarnOnUnusedTemplates = false,

    // Safety (checks compile in when ENABLE_UNITY_COLLECTIONS_CHECKS or UNITY_DOTS_DEBUG is defined)
    MaxSubmissionIterations = 10,               // Prevent circular submission feedback
    AssertNoTimeInFixedPhase = false,           // true → time properties throw on WorldAccessor (NaN in jobs) during fixed phase

    // Logging (editor, development builds, or TRECS_LOGGING_ENABLED)
    MinLogLevel = LogLevel.Warning,             // Minimum severity for Trecs log messages
};
```

## World lifecycle

```csharp
// 1. Build
var world = new WorldBuilder()
    .AddTemplate(...)
    .Build();

// 2. (Optional) Add systems
world.AddSystem(new FooSystem());

// 3. Initialize — allocates storage, locks system list, builds the global
//    entity, then runs OnReady hooks
world.Initialize();

// 4. (Optional) Standalone WorldAccessor for non-system code
var accessor = world.CreateAccessor(AccessorRole.Unrestricted);

// 5. Game loop
while (running)
{
    world.Tick();       // EarlyPresentation → Input + Fixed catch-up → Presentation
    world.LateTick();   // LatePresentation
}

// 6. Cleanup — removes all entities, runs OnShutdown hooks (reverse of OnReady),
//    then tears down state
world.Dispose();
```

`BuildAndInitialize()` combines steps 1 and 3. Use it when no systems need to be added post-`Build()`.

For the per-frame breakdown of what `Tick()` and `LateTick()` run, see [the phase diagram](systems.md#phase-diagram).

## WorldAccessor

`WorldAccessor` is the primary main-thread runtime handle — a `readonly struct` usable in both C# and Burst (check `.IsCreated` instead of `!= null`; `WorldAccessor` also converts implicitly to `ConcurrentWorld`). Systems receive one via source generation. For non-system code (initialization, lifecycle hooks, debug tooling, or event callbacks), create one manually:

```csharp
var accessor = world.CreateAccessor(AccessorRole.Unrestricted);
```

`AccessorRole` controls which operations the accessor may perform — see [Accessor Roles](../advanced/accessor-roles.md) for the full matrix. C#-only members (such as `Events`, `Submit`, `WorldInfo`, `BlobCache`, and `KickJobs`) compile only outside Burst.

`WorldAccessor` exposes:

- **[Entity operations](../entity-management/structural-changes.md)** — `AddEntity<T>()`, `RemoveEntitiesWithTags<T>()`, `ReserveEntityHandles`, and `Submit()` (per-entity `Remove`, `SetTag<T>`, and `UnsetTag<T>` live on `EntityHandle` and `EntityIndex`)
- **[Component access](components.md)** — `GlobalComponent<T>()`, `ComponentBuffer<T>(group)`, and `Component<T>` / `TryComponent<T>` by `EntityIndex` (or via `EntityHandle.Component<T>(world)`)
- **[Queries](../data-access/queries-and-iteration.md)** — `Query()`, `CountAllEntities()`, `CountEntitiesWithTags<T>()`, `CountEntitiesInGroup(group)`, `GroupHasTag<T>`, `GroupHasComponent<T>`
- **[Sets](../entity-management/sets.md)** — `Set<T>()` and `Set(SetId)` with `Read`, `Write`, and deferred operations
- **[Events](../entity-management/entity-events.md)** — `Events` builder for entity and frame lifecycle subscriptions (C# only)
- **[Time](../advanced/time-and-rng.md)** — `DeltaTime`, `ElapsedTime`, `Frame`, `Fixed*`, `Variable*`, and `InterpolatedFixedElapsedTime`
- **[RNG](../advanced/time-and-rng.md)** — `Rng`, `FixedRng`, `VariableRng` (returned by `ref` — use `ref var rng = ref World.Rng`)
- **[Heap](../experimental/pointers.md)** — `BlobCache` (C# only), plus `WorldAccessor` itself is passed to `ObjectRef`, `BlobRef`, `NativeHeapPtr`, `NativeBlobRef`, `TrecsList`, `TrecsArray`, and `TrecsDictionary` factories
- **[Jobs](../performance/jobs-and-burst.md)** — `ToConcurrent()`, `TrackExternalJob`, `KickJobs()`, and `SyncMainThread`
- **Global entity** — `GlobalEntityHandle`, `GlobalEntityIndex`, and `GlobalComponent<T>()`
- **System and playback control** — `SetSystemEnabled`, `SetSystemPaused`, `IsSystemEffectivelyEnabled`, `IsPaused`, `FixedIsPaused`, `StepFixedFrame`
- **Metadata** — `WorldInfo` for template and storage introspection (C# only)

!!! note "Safety checks and exceptions"
    `TrecsAssert` and runtime safety checks compile in only when `ENABLE_UNITY_COLLECTIONS_CHECKS` (Unity Editor) or `UNITY_DOTS_DEBUG` (opt-in player define) is set, and throw `InvalidOperationException` in both C# and Burst. `TrecsException` is reserved for external data validation (snapshots, recordings, and blobs), which runs in every build.
