<div class="hero" markdown>

<div class="hero-text" markdown>

# Trecs

A high-performance Entity Component System for Unity, built for **deterministic simulation, Burst/Jobs, and recording/playback/rollback**.

</div>

![Trecs](assets/logo.png)

</div>

!!! info "0.x status"
    Trecs is currently 0.x. Core APIs are stable in design, though minor releases ahead of 1.0 may include breaking changes. Features under [Experimental](experimental/index.md) are explicitly in flux.

## Features

- **Cache-friendly storage.** Components live in contiguous structure-of-arrays buffers grouped by tag set.
- **Composable building blocks.** Aspects bundle component access; sets give sparse subsets without restructuring storage; templates declare entity blueprints with inheritance and partitions.
- **Burst and Jobs with automatic dependency tracking.** A source generator emits parallel jobs from `[WrapAsJob]` methods or manual job structs, compiles opted-in systems and callbacks with Burst (`[RunInBurst]` or `BurstByDefault`), and chains `JobHandle` dependencies from component reads and writes automatically.
- **Deterministic by construction.** Fixed-timestep simulation, seeded RNG, isolated input, and built-in snapshot / record / replay with desync detection.
- **Editor tooling.** A live entity inspector and a record / scrub / fork timeline window for diagnosing transient bugs.

## Quick Start

```csharp
// 1. Components — unmanaged structs holding per-entity data
public partial struct Position : IEntityComponent { public float3 Value; }
public partial struct Velocity : IEntityComponent { public float3 Value; }

// 2. A tag — an entity category
public struct PlayerTag : ITag { }

// 3. A template — the entity blueprint
public partial class PlayerEntity : ITemplate, ITagged<PlayerTag>
{
    Position Position;
    Velocity Velocity;
}

// 4. A system — logic that runs over matching entities
public partial class MovementSystem : ISystem
{
    [ForEachEntity(typeof(PlayerTag))]
    void Execute(ref Position position, in Velocity velocity)
    {
        position.Value += velocity.Value * World.DeltaTime;
    }
}

// 5. Build and run
var world = new WorldBuilder()
    .AddTemplate(PlayerEntity.Template)
    .AddSystem(new MovementSystem())
    .BuildAndInitialize();

// In a MonoBehaviour:
void Update()     => world.Tick();
void LateUpdate() => world.LateTick();
void OnDestroy()  => world.Dispose();
```

Inside a system, `World` is a source-generated property that gives access to the running world for the current phase.

## Where to go next

<div class="grid cards" markdown>

-   :material-rocket-launch:{ .lg .middle } **[Getting Started](getting-started.md)**

    ---

    Install Trecs and run your first entity in a Unity scene.

-   :material-cube-outline:{ .lg .middle } **[Core: World Setup](core/world-setup.md)**

    ---

    Reference for `WorldBuilder`, lifecycle, and `WorldAccessor`.

-   :material-book-open-variant:{ .lg .middle } **[Glossary](glossary.md)**

    ---

    The terms — Partition, Set, Tag, Aspect, Accessor — and how they relate.

-   :material-puzzle-outline:{ .lg .middle } **[Samples](samples/index.md)**

    ---

    A progressive tutorial series plus full sample games.

-   :material-help-circle-outline:{ .lg .middle } **[FAQ](guides/faq.md)**

    ---

    Quick answers to common questions about scope, limits, and design choices.

-   :material-compare:{ .lg .middle } **[Trecs vs Unity ECS](guides/trecs-vs-unity-ecs.md)**

    ---

    Side-by-side comparison to help evaluate the framework.

</div>
