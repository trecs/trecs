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

- Systems are `partial class` — the source generator fills in the rest. A `partial struct` with `[RunInBurst]` runs [in Burst](../performance/jobs-and-burst.md#systems-in-burst).
- You construct systems yourself (`new SpinnerSystem(...)`) and register them with [`WorldBuilder`](world-setup.md#worldbuilder).
- `World` is a source-generated property that returns the system's `SystemWorld`. It is *not* the `World` class itself. Each system gets its own, with the [permissions](../advanced/accessor-roles.md) of its phase. It has every member of `WorldAccessor`. Burst refuses, at compile time, the members that reach the `WorldAccessor` class: events, entity adds by tag set, system control and the like.

## ForEachEntity

`[ForEachEntity]` marks a method for source-generated entity iteration. The generator emits the query and loop. The most common shape is a single tag scope plus either an aspect or a few component refs:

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

Pick one style of component access per method — refs *or* an aspect, not both.

### Scope options

The attribute properties below control *which* entities the method iterates over.

- **`typeof(A), typeof(B)`** — entities must have all listed tags.
- **`Without = typeof(T)`** / **`Withouts = new[] { ... }`** — exclude entities tagged with the given tag(s).
- **`MatchByComponents = true`** — match every template that declares the component parameters, regardless of tags.  When set, providing a tag is optional.
- **`Set = typeof(MySet)`** — restrict iteration to members of a set. See [Sets](../entity-management/sets.md).

```csharp
// Combining scope properties
[ForEachEntity(typeof(GameTags.Enemy), Without = typeof(GameTags.Dead))]
void Execute(in EnemyView enemy) { ... }
```

### Extra parameters

Beyond component refs or an aspect, a method can also receive any of these:

- **`EntityHandle`** — the stable handle for the iterated entity. Carries the entity-targeted ops (`Component<T>(world)`, `Remove(world)`, `SetTag<T>(world)`, `AddInput<T>(world, v)`, …); store it on another component when you need a long-lived reference.
- **`WorldAccessor`** — the system's accessor (main-thread only).
- **`NativeWorldAccessor`** — job-safe world access (`[WrapAsJob]` only).
- **`[GlobalIndex] int`** — see [Cross-partition index](#cross-partition-index).
- **`[PassThroughArgument]`** — a value the caller forwards in. See [PassThroughArgument](#passthroughargument).
- **`[FromSingleEntity]`** / **`[FromGlobalEntity]`** — a singleton entity hoisted out of the loop. See [FromSingleEntity](#fromsingleentity).

### The Execute method

A system has at most one method named `Execute`, which runs once per frame in the system's phase. It takes one of three forms:

- **`[ForEachEntity]`** — source-generated iteration. The most common form.
- **Plain `void Execute()`** — manual entry point where you write your own queries and loops. Required when a system has multiple `[ForEachEntity]` methods, so you can call them in order from Execute.
- **`[WrapAsJob]` static method** — a `[ForEachEntity]` method that runs as a parallel job, in Burst with `[RunInBurst]` on it or on the system. See [Jobs & Burst](../performance/jobs-and-burst.md).

A system without `Execute` only orders other systems through `[ExecuteAfter]`/`[ExecuteBefore]`, or handles entity events and `OnReady`/`OnShutdown`. It is left out of the per-frame run, and enabling or pausing it does nothing.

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

A system can iterate several entity groups. Provide an explicit `Execute()` that calls each in order:

```csharp
[ExecuteIn(SystemPhase.Presentation)]
public partial class BallRendererSystem : ISystem
{
    [ForEachEntity(typeof(BallTags.Ball), typeof(BallTags.Active))]
    void RenderActive(in ActiveBallView ball) { /* ... */ }

    [ForEachEntity(typeof(BallTags.Ball), typeof(BallTags.Resting))]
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

## Update phases

Systems run in one of five phases, controlled by `[ExecuteIn(...)]`. Each rendered frame, they execute in this order:

| Phase | Attribute | Typical use |
|-------|-----------|-------------|
| `EarlyPresentation` | `[ExecuteIn(SystemPhase.EarlyPresentation)]` | Variable-cadence sampling that needs to run before fixed update |
| `Input` | `[ExecuteIn(SystemPhase.Input)]` | Reading player input — runs just-in-time before each fixed step |
| `Fixed` | *(default)* | Deterministic simulation, physics, game logic |
| `Presentation` | `[ExecuteIn(SystemPhase.Presentation)]` | Rendering, transform sync, interpolation reads |
| `LatePresentation` | `[ExecuteIn(SystemPhase.LatePresentation)]` | Post-animation corrections — driven by `World.LateTick` |

The fixed phase runs at a fixed timestep (default 1/60s) and may run multiple times per rendered frame to catch up — or zero times if rendering is faster than the fixed rate. Each fixed step is preceded by the input phase. Presentation and LatePresentation run once per rendered frame.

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

Trecs doesn't hook into Unity's update loop automatically. Drive it from a `MonoBehaviour`:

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

Outstanding jobs complete at every phase boundary. See [Dependency Tracking](../performance/dependency-tracking.md#phase-boundaries).

## System ordering

Within a phase, declare execution order with `[ExecuteAfter]` and `[ExecuteBefore]`:

```csharp
[ExecuteAfter(typeof(SpawnSystem))]
public partial class LifetimeSystem : ISystem { }

[ExecuteBefore(typeof(RenderSystem))]
public partial class PhysicsSystem : ISystem { }
```

Or declare the constraint at the builder level:

```csharp
new WorldBuilder()
    .AddSystemOrderConstraint(typeof(SpawnSystem), typeof(LifetimeSystem))
    // ...
```

As an alternative to per-pair constraints, `[ExecutePriority(int)]` positions a system broadly within its phase (default `0`; higher = later). Useful when you want a system to run before *everything* (or after everything) without naming each peer:

```csharp
[ExecutePriority(-10)]  // Runs before systems with default priority
public partial class EarlySystem : ISystem { }

[ExecutePriority(10)]   // Runs after systems with default priority
public partial class LateSystem : ISystem { }
```

Explicit constraints (`[ExecuteAfter]` / `[ExecuteBefore]`) always win over priority. Priority only orders systems with no constraint between them.

## OnReady hook

Declare `public void OnReady()` on a system to run one-time setup once the world is fully built but before the first tick. Two common uses:

- **Subscribing to entity lifecycle events** — registering at `OnReady` time means no spawns are missed from frame zero onward. See [Entity Events](../entity-management/entity-events.md).
- **Initializing global components** — the global entity exists by `OnReady`, so `World.GlobalComponent<T>().Write` is available.

```csharp
public partial class EnemyTracker : ISystem
{
    IDisposable _enemyAddedSub;

    public void OnReady()
    {
        _enemyAddedSub = World.Events.EntitiesWithTags<GameTags.Enemy>().OnAdded(OnEnemyAdded);
    }

    public void OnShutdown() => _enemyAddedSub?.Dispose();

    [ForEachEntity]
    void OnEnemyAdded(in Health hp) { /* ... */ }
}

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

`OnReady` runs in execution order: by phase, then by `[ExecuteAfter]` / `[ExecuteBefore]`, then `[ExecutePriority]`, then registration order as the tie-breaker. To make one system's `OnReady` run after another's, use `[ExecuteAfter]` — the same constraint controls runtime order.

## OnShutdown hook

Declare `public void OnShutdown()` on a system to run one-time teardown when the world is disposed — releasing native resources, unsubscribing from external events, flushing final state.

```csharp
public partial class RendererSystem : ISystem
{
    GraphicsBuffer _instanceBuffer;

    public void OnReady() => _instanceBuffer = new GraphicsBuffer(/* ... */);
    public void OnShutdown() => _instanceBuffer?.Release();
}
```

`OnShutdown` runs in **reverse** `OnReady` order, so a system can rely on its `[ExecuteAfter]` dependencies still being alive when it tears down.

Both hooks are members of `ISystem` with empty defaults. Declare them as `public void` when you need them; the generated code calls only the ones the system declares.

### What the world looks like inside OnShutdown

Just before the first `OnShutdown` hook runs, the world removes every non-global entity (firing `OnRemoved` observers one last time). So inside `OnShutdown`:

- **Non-global queries are empty** — `Count()`, `[ForEachEntity]`, etc. see zero entities.
- **The global entity is still alive** — `World.GlobalComponent<T>()` still works.
- **`OnRemoved` observers already fired** for everything else, so cleanup keyed off entity removal has happened. Release any resources you allocated in `OnReady` here.

## Registering systems

Register systems with the world builder, or on the `World` after `Build()` when constructors need a live `World`. See [World Setup](world-setup.md#adding-systems).

```csharp
new WorldBuilder()
    .AddSystem(new SpinnerSystem(rotationSpeed: 2f))
    .AddSystem(new SpinnerGameObjectUpdater(gameObjectRegistry))
    .AddSystem(new LifetimeSystem())
    .BuildAndInitialize();
```

---

## PassThroughArgument

`[PassThroughArgument]` lets the caller pass values into a `[ForEachEntity]` method. The generated method takes one parameter per attributed argument:

```csharp
[RunInBurst]
public partial class ParticleBoundSystem : ISystem
{
    readonly float _halfSize;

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

Useful for configuration values or precomputed data that aren't components on the iterated entities. Works with both main-thread and `[WrapAsJob]` methods. Values must be unmanaged when used with jobs.

## FromSingleEntity

`[FromSingleEntity]` resolves a parameter to the unique entity with a given tag. The framework runs the equivalent of `World.Query().WithTags<...>().SingleHandle()` once before the body, asserts exactly one match, and binds the result.

`[FromGlobalEntity]` is shorthand for `[FromSingleEntity(typeof(TrecsTags.Globals))]` — use it when targeting the global entity.

```csharp
void Execute([FromGlobalEntity] ref Score score)
{
    score.Value += 1;
}
```

Tags must be hardcoded in the attribute (e.g. `[FromSingleEntity(typeof(MyTag))]`). This is similar to calling `World.Query().WithTags(...).SingleHandle()`.

`[FromSingleEntity]` works in four contexts:

- **Plain `Execute`** — runs once per call; every singleton is hoisted before the body.
- **Mixed with `[ForEachEntity]`** — the singleton is resolved once before the loop and reused for every iteration.
- **`[WrapAsJob]` static methods** — singletons become job-struct fields wired up at schedule time.
- **Hand-written job-struct fields** — `[FromSingleEntity]` directly on a field of an `IJobFor` makes the generator populate it (same as `[FromWorld]` for other field kinds).

For a complete `[FromSingleEntity]` example tracking a single head entity, see [Sample 11 — Snake](../samples/11-snake.md).

## Cross-partition index

Mark an `int` parameter with `[GlobalIndex]` to receive a unique index spanning every partition iterated by the call. The first entity gets `0`, the next `1`, and so on through `total − 1`, even across multiple partitions.

```csharp
[ForEachEntity]
public void Execute(in Position position, [GlobalIndex] int globalIndex)
{
    Instances[globalIndex] = new InstanceData { Position = position.Value };
}
```

Useful when filling a contiguous output buffer that spans multiple partitions — e.g. packed data for instanced rendering. The per-partition iteration index resets at each partition boundary; `[GlobalIndex]` doesn't.

## Entity operations from inside a system

Systems can mutate world state through the source-generated `World` property:

```csharp
World.AddEntity<SampleTags.Sphere>()
    .Set(new Position(float3.zero))
    .Set(new Lifetime(5f));

handle.Remove(World);
ball.UnsetTag<BallTags.Active>(World);   // partition transition

float dt = World.DeltaTime;
float random = World.Rng.Next();
```

See [Structural Changes](../entity-management/structural-changes.md) for the deferred-submission semantics.
