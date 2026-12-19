# Systems

Systems contain the per-frame logic that runs over entities. Every system implements `ISystem`.

## A first system

```csharp
public partial class SpinnerSystem : ISystem
{
    readonly float _rotationSpeed;

    public SpinnerSystem(float rotationSpeed) => _rotationSpeed = rotationSpeed;

    [ForEachEntity(typeof(Spinner))]
    void Execute(ref Rotation rotation)
    {
        float angle = World.DeltaTime * _rotationSpeed;
        rotation.Value = math.mul(rotation.Value, quaternion.RotateY(angle));
    }
}
```

- Systems are `partial class` or `partial struct` types — the source generator fills in the wiring. A `partial struct` system with `[RunInBurst]` runs its lifecycle methods and frame hooks directly [in Burst](../performance/jobs-and-burst.md#systems-in-burst).
- You construct systems yourself (`new SpinnerSystem(...)`) and register them with [`WorldBuilder`](world-setup.md#worldbuilder). Apply `[AllowMultiple]` when you need more than one instance of the same system type in a world.
- `World` is a source-generated property returning the system's `WorldAccessor` (a `readonly struct`, *not* the `World` class itself). Each system receives its own accessor carrying the [permissions](../advanced/accessor-roles.md) of its phase. In Burst-compiled methods, only Burst-compatible `WorldAccessor` members compile; C#-only members (such as `Events`, `Submit`, `WorldInfo`, `BlobCache`, and `KickJobs`) require C#.

## ForEachEntity

`[ForEachEntity]` marks a method for source-generated entity iteration. The generator emits the query and loop. The most common shape is a tag filter paired with either an aspect or component references:

```csharp
// Using an aspect — bundled access for related components
[ForEachEntity(typeof(GameTags.Enemy))]
void Execute(in EnemyView enemy)
{
    enemy.Position += enemy.Velocity * World.DeltaTime;
}

// Using component refs directly
[ForEachEntity(typeof(GameTags.Enemy))]
void Execute(ref Position position, in Velocity velocity)
{
    position.Value += velocity.Value * World.DeltaTime;
}
```

Pick one style of component access per method — component refs *or* an aspect, not both.

### Scope options

The attribute properties below control which entities the method iterates over:

- **`typeof(A), typeof(B)`** — entities must have all listed tags.
- **`Without = typeof(T)`** / **`Withouts = new[] { ... }`** — exclude entities tagged with the given tag(s).
- **`MatchByComponents = true`** — match every template that declares the component parameters, regardless of tags. When set, providing a tag is optional.
- **`Set = typeof(MySet)`** — restrict iteration to members of a set. See [Sets](../entity-management/sets.md).

```csharp
// Combining scope properties
[ForEachEntity(typeof(GameTags.Enemy), Without = typeof(GameTags.Dead))]
void Execute(in EnemyView enemy) { ... }
```

### Extra parameters

Beyond component refs or an aspect, a `[ForEachEntity]` method can also accept:

- **`EntityHandle`** — stable handle for the current entity (`Component<T>(world)`, `Remove(world)`, `SetTag<T>(world)`, `AddInput<T>(world, value)`). Store it on another component for long-lived references.
- **`EntityIndex`** — transient direct storage index for the current entity. See [EntityIndex](../advanced/entity-index.md).
- **`WorldAccessor`** — the system's accessor (main-thread methods and static entity callbacks).
- **`ConcurrentWorld`** — job-safe world handle (`[WrapAsJob]` and static entity callbacks).
- **Set views** — `SetAccessor<T>`, `SetRead<T>`, or `SetWrite<T>` on the main thread; `JobSetRead<T>` or `SetCommandBuffer<T>` in `[WrapAsJob]`.
- **`[GlobalIndex] int`** — packed cross-group index (`[WrapAsJob]` and manual job structs only; see [Cross-group index](#cross-partition-index)).
- **`[PassThroughArgument]`** — a value forwarded by the caller. See [PassThroughArgument](#passthroughargument).
- **`[FromSingleEntity]`** / **`[FromGlobalEntity]`** — a singleton entity hoisted out of the loop. See [FromSingleEntity](#fromsingleentity).

### The Execute method

A system has at most one method named `Execute`, which runs once per frame in the system's phase. It takes one of three forms:

- **`[ForEachEntity]`** — source-generated main-thread iteration.
- **Plain `void Execute()`** — manual entry point where you run your own queries, schedule jobs, or invoke multiple `[ForEachEntity]` methods in order.
- **`[WrapAsJob]` static method** — a `[ForEachEntity]` method compiled into a parallel job (and Burst-compiled when opted in with `[RunInBurst]` or `BurstByDefault`). See [Jobs & Burst](../performance/jobs-and-burst.md).

`Execute` is optional. A system without `Execute` can order other systems via `[ExecuteAfter]` / `[ExecuteBefore]`, run `OnReady` / `OnShutdown`, or host declarative entity callbacks and frame event hooks. It is skipped during per-frame updates, and enabling or pausing it has no effect.

```csharp
// Manual Execute
public partial class DamageSystem : ISystem
{
    public void Execute()
    {
        foreach (var enemy in EnemyView.Query(World).WithTags<GameTags.Enemy>())
        {
            if (enemy.Health <= 0)
                enemy.Remove(World);
        }
    }

    partial struct EnemyView : IAspect, IRead<Health> { }
}
```

### Multiple ForEachEntity methods

A system can iterate several entity groups by calling each helper method from an explicit `Execute()`:

```csharp
[ExecuteIn(SystemPhase.Presentation)]
public partial class BallRendererSystem : ISystem
{
    [ForEachEntity(typeof(BallTags.Ball), typeof(BallTags.Active))]
    void RenderActive(in ActiveBallView ball) { /* ... */ }

    [ForEachEntity(typeof(BallTags.Ball), Without = typeof(BallTags.Active))]
    void RenderResting(in RestingBallView ball) { /* ... */ }

    public void Execute()
    {
        RenderActive();
        RenderResting();
    }

    partial struct ActiveBallView : IAspect, IRead<Position, GameObjectId> { }
    partial struct RestingBallView : IAspect, IRead<Position, GameObjectId> { }
}
```

## Declarative callbacks and frame hooks

Systems can react to entity additions, removals, and frame lifecycle events directly with attributes instead of wiring manual `World.Events` subscriptions:

- **`[OnAdded]` / `[OnRemoved]`** on a `[ForEachEntity]` method run for each matching entity added or removed during submission. `static` methods compile with Burst when opted in via `[RunInBurst]`; instance methods run in C#.
- **Frame event hooks** (`[OnSubmissionStarted]`, `[OnSubmissionCompleted]`, `[OnDeserializeStarted]`, `[OnDeserializeCompleted]`, `[OnFixedUpdateStarted]`, `[OnFixedUpdateCompleted]`, `[OnVariableUpdateStarted]`, `[OnVariableUpdateCompleted]`, `[OnInputsApplied]`) on parameterless instance methods run automatically at those points in the loop — and run in Burst on `[RunInBurst]` struct systems.

```csharp
// From Sample 15 — Reactive Events (no Execute method required)
[RunInBurst]
public partial struct BubblePeakTrackerSystem : ISystem
{
    [OnRemoved]
    [ForEachEntity(typeof(SampleTags.Bubble))]
    static void OnBubbleRemoved(in Position position, [FromGlobalEntity] ref GameStats stats)
    {
        stats.HighestPopY = math.max(stats.HighestPopY, position.Value.y);
    }

    [OnSubmissionCompleted]
    void OnSubmitted()
    {
        ref var stats = ref World.GlobalComponent<GameStats>().Write;
        if (stats.AliveCount > stats.PeakAliveCount)
            stats.PeakAliveCount = stats.AliveCount;
    }
}
```

See [Entity Events](../entity-management/entity-events.md) for priorities, manual registration (`AutoRegister = false`), and `World.Events` subscriptions.

## Update phases

Systems run in one of five phases, controlled by `[ExecuteIn(...)]`:

| Phase | Attribute | Typical use |
|-------|-----------|-------------|
| `EarlyPresentation` | `[ExecuteIn(SystemPhase.EarlyPresentation)]` | Variable-cadence sampling that needs to run before fixed update |
| `Input` | `[ExecuteIn(SystemPhase.Input)]` | Reading player input — runs just-in-time before each fixed step |
| `Fixed` | *(default)* | Deterministic simulation, physics, game logic |
| `Presentation` | `[ExecuteIn(SystemPhase.Presentation)]` | Rendering, transform sync, interpolation reads |
| `LatePresentation` | `[ExecuteIn(SystemPhase.LatePresentation)]` | Post-animation corrections — driven by `World.LateTick` |

The fixed phase runs at a fixed timestep (default 1/60 s) and may execute multiple times per rendered frame to catch up — or zero times if rendering is faster than the fixed rate. Each fixed step is preceded by the `Input` phase and input application. `Presentation` and `LatePresentation` run once per rendered frame.

### Per-frame execution order { #phase-diagram }

```text
Unity Update()  ──▶  World.Tick()

      ┌───────────────────────┐
      │   EarlyPresentation   │   once per Tick
      └───────────┬───────────┘
                  │
      ┌───────────▼───────────────────────┐
      │  Fixed catch-up loop              │   0..N iterations,
      │                                   │   based on accumulated
      │       ┌─────────────────┐         │   variable time
      │       │      Input      │         │
      │       └────────┬────────┘         │
      │                ▼                  │
      │       ┌─────────────────┐         │
      │       │   ApplyInputs   │         │
      │       └────────┬────────┘         │
      │                ▼                  │
      │       ┌─────────────────┐         │
      │       │      Fixed      │         │
      │       └────────┬────────┘         │
      │                ▼                  │
      │       ┌─────────────────┐         │
      │       │   submission    │         │
      │       └─────────────────┘         │
      └───────────┬───────────────────────┘
                  │
      ┌───────────▼───────────┐
      │     Presentation      │   once per Tick
      └───────────────────────┘


Unity LateUpdate()  ──▶  World.LateTick()

      ┌───────────────────────┐
      │    LatePresentation   │   once per LateTick
      └───────────┬───────────┘
                  │
                  ▼
          ┌───────────────┐
          │  submission   │   final flush
          └───────────────┘
```

Trecs does not hook into Unity's update loop automatically. Drive it from a `MonoBehaviour`:

```csharp
public class GameLoop : MonoBehaviour
{
    World _world;

    void Start()
    {
        _world = new WorldBuilder()
            .AddTemplate(PlayerEntity.Template)
            .AddSystem(new MovementSystem())
            .BuildAndInitialize();
    }

    void Update()     => _world.Tick();      // EarlyPresentation → Input+Fixed catch-up → Presentation
    void LateUpdate() => _world.LateTick();  // LatePresentation
    void OnDestroy()  => _world.Dispose();
}
```

See [Dependency Tracking](../performance/dependency-tracking.md#phase-boundaries) for how job fences behave at phase boundaries.

## System ordering

Within a phase, declare execution order with `[ExecuteAfter]` and `[ExecuteBefore]`:

```csharp
[ExecuteAfter(typeof(SpawnSystem))]
public partial class LifetimeSystem : ISystem { }

[ExecuteBefore(typeof(RenderSystem))]
public partial class PhysicsSystem : ISystem { }
```

Or declare the constraint on `WorldBuilder`:

```csharp
new WorldBuilder()
    .AddSystemOrderConstraint(typeof(SpawnSystem), typeof(LifetimeSystem))
    // ...
```

As an alternative to per-pair constraints, `[ExecutePriority(int)]` positions a system broadly within its phase (default `0`; higher runs later). Use it when a system should run before or after peers without naming each one:

```csharp
[ExecutePriority(-10)]  // Runs before systems with default priority
public partial class EarlySystem : ISystem { }

[ExecutePriority(10)]   // Runs after systems with default priority
public partial class LateSystem : ISystem { }
```

Explicit constraints (`[ExecuteAfter]` / `[ExecuteBefore]`) always take precedence over priority. Priority only orders systems with no explicit constraint between them.

## OnReady hook

Declare `public void OnReady()` on a system to run one-time setup after the world is initialized and before the first tick. Because the global entity is already submitted before `OnReady` runs, `World.GlobalComponent<T>().Write` is ready immediately (and `OnAdded` handlers subscribed in `OnReady` do not fire for global-entity creation).

```csharp
public partial class ScoreSystem : ISystem
{
    readonly int _startingLives;

    public ScoreSystem(int startingLives) => _startingLives = startingLives;

    public void OnReady()
    {
        World.GlobalComponent<Score>().Write = new Score { Lives = _startingLives };
    }
}
```

`OnReady` runs in execution order: by phase, then `[ExecuteAfter]` / `[ExecuteBefore]`, then `[ExecutePriority]`, then registration order as the tie-breaker.

## OnShutdown hook

Declare `public void OnShutdown()` on a system to run one-time teardown when the world is disposed — releasing native buffers, unsubscribing from external events, or flushing final state:

```csharp
public partial class RendererSystem : ISystem
{
    GraphicsBuffer _instanceBuffer;

    public void OnReady() => _instanceBuffer = new GraphicsBuffer(/* ... */);
    public void OnShutdown() => _instanceBuffer?.Release();
}
```

`OnShutdown` runs in **reverse** `OnReady` order, so a system can rely on its `[ExecuteAfter]` dependencies still being alive during teardown.

Both `OnReady` and `OnShutdown` are optional members of `ISystem`; generated code calls only the hooks a system declares.

### What the world looks like inside OnShutdown

Just before the first `OnShutdown` hook runs, the world removes every non-global entity (firing `OnRemoved` callbacks one last time). Inside `OnShutdown`:

- **Non-global queries are empty** — `Count()` and `[ForEachEntity]` see zero entities.
- **The global entity is still alive** — `World.GlobalComponent<T>()` still works.
- **`OnRemoved` callbacks have already run** for all non-global entities. Release any system-owned resources allocated in `OnReady` here.

## Registering systems

Register systems on `WorldBuilder`, or on `World` after `Build()` (before `Initialize()`) when constructors need a live `World`. See [World Setup](world-setup.md#adding-systems).

```csharp
new WorldBuilder()
    .AddSystem(new SpinnerSystem(rotationSpeed: 2f))
    .AddSystem(new SpinnerGameObjectUpdater(gameObjectRegistry))
    .AddSystem(new LifetimeSystem())
    .BuildAndInitialize();
```

---

## PassThroughArgument

`[PassThroughArgument]` forwards caller-supplied values into a `[ForEachEntity]` method. The generated call site takes one parameter per attributed argument:

```csharp
[RunInBurst]
public partial class ParticleBoundSystem : ISystem
{
    readonly float _halfSize;

    public ParticleBoundSystem(float areaSize) => _halfSize = areaSize / 2f;

    [ForEachEntity(typeof(SampleTags.Particle))]
    [WrapAsJob]
    static void ExecuteAsJob(
        ref Velocity velocity,
        ref Position position,
        [PassThroughArgument] float halfSize)
    {
        if (position.Value.x > halfSize || position.Value.x < -halfSize)
            velocity.Value.x = -velocity.Value.x;
    }

    public void Execute() => ExecuteAsJob(_halfSize);
}
```

This works for main-thread `[ForEachEntity]` methods, `[WrapAsJob]` methods, and manual `[OnAdded]` / `[OnRemoved]` registrations. Pass-through values must be unmanaged when used in Burst jobs or static Burst callbacks.

## FromSingleEntity

`[FromSingleEntity]` resolves a parameter to the unique entity matching a tag set. Trecs resolves the singleton once before the method body, asserts exactly one match, and binds the component or aspect.

`[FromGlobalEntity]` is shorthand for `[FromSingleEntity(typeof(TrecsTags.Globals))]` for reading or writing components on the global entity:

```csharp
void Execute([FromGlobalEntity] ref Score score)
{
    score.Value += 1;
}
```

Tags are specified directly in the attribute (for example, `[FromSingleEntity(typeof(MyTag))]`). `[FromSingleEntity]` works in four contexts:

- **Plain `Execute`** — resolves every singleton once before the body.
- **Mixed with `[ForEachEntity]`** — resolves the singleton once before the loop and reuses it for every entity.
- **`[WrapAsJob]` static methods** — wires the singleton as a job field at schedule time.
- **Manual job-struct fields** — place `[FromSingleEntity]` or `[FromGlobalEntity]` on a `ComponentRead<T>` or `ComponentWrite<T>` field of a Trecs job struct so the generator populates it automatically.

For a complete `[FromSingleEntity]` example, see [Sample 11 — Snake](../samples/11-snake.md).

## Cross-group index { #cross-partition-index }

Inside a `[WrapAsJob]` method or a manual component-mode job struct, mark an `int` parameter with `[GlobalIndex]` to receive a packed `0..total - 1` index spanning every group matched by the job (unlike the per-group loop index, which resets at each group boundary):

```csharp
[RunInBurst]
public partial struct CopyPositionsSystem : ISystem
{
    NativeArray<float3> _outputs;

    public CopyPositionsSystem(NativeArray<float3> outputs) : this() => _outputs = outputs;

    [ForEachEntity(typeof(DocTags.Unit))]
    [WrapAsJob]
    static void CopyPositions(
        in Position pos,
        [GlobalIndex] int globalIndex,
        [PassThroughArgument] NativeArray<float3> outputs)
    {
        outputs[globalIndex] = pos.Value;
    }

    public void Execute() => CopyPositions(_outputs);
}
```

`[GlobalIndex]` is only supported in jobs (not on main-thread `[ForEachEntity]` methods). It is useful when writing into a single contiguous output array for instanced rendering.

## Entity operations from inside a system

Systems mutate world state through the source-generated `World` property:

```csharp
var handle = World.AddEntity<SampleTags.Sphere>()
    .Set(new Position(float3.zero))
    .Set(new Lifetime(5f))
    .Handle;

handle.Remove(World);
handle.UnsetTag<BallTags.Active>(World);  // partition transition

float dt = World.DeltaTime;
ref var rng = ref World.Rng;              // Rng is a struct — take by ref!
float random = rng.Next();
```

See [Structural Changes](../entity-management/structural-changes.md) for deferred submission semantics and [Time & RNG](../advanced/time-and-rng.md) for `Rng` value semantics.
