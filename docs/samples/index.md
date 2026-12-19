# Samples

A progressive tutorial series plus full game samples. Each builds on the previous.

## Tutorial series (Trecs 101)

| # | Sample | Concepts |
|---|--------|----------|
| 01 | [Hello Entity](01-hello-entity.md) | Components, tags, templates, systems, world setup |
| 02 | [Spawn & Destroy](02-spawn-and-destroy.md) | Entity lifecycle, dynamic spawning, timed destruction |
| 03 | [Aspects](03-aspects.md) | Bundled component access for clean iteration |
| 04 | [Predator Prey](04-predator-prey.md) | Cross-entity references, template inheritance |
| 05 | [Job System](05-job-system.md) | Burst compilation, parallel jobs, `[WrapAsJob]`, manual job structs |
| 06 | [Partitions](06-partitions.md) | Template partitions, partition transitions, partition-filtered iteration |
| 07 | [Feeding Frenzy](07-feeding-frenzy.md) | Complex simulation, visual smoothing, Burst struct systems, multiple interacting systems |
| 08 | [Sets](08-sets.md) | Dynamic entity subsets, overlapping membership |
| 09 | [Interpolation](09-interpolation.md) | Fixed-to-variable timestep interpolation |
| 10 | [Dynamic Collections](10-dynamic-collections.md) | Five trail-storage strategies: `ObjectRef` Queue, `FixedArray`, `FixedList`, `TrecsList`, `TrecsArray` |
| 13 | [Aspect Interfaces](13-aspect-interfaces.md) | Shared aspect contracts via `partial interface` for reusable cross-species helpers |
| 14 | [Blob Seed Pattern](14-blob-seed-pattern.md) | Content-pipeline-stable `BlobId`s for shared immutable `BlobRef` assets |
| 15 | [Reactive Events](15-reactive-events.md) | `World.Events` observers, declarative Burst `[OnRemoved]` callbacks, and `[OnSubmissionCompleted]` frame hooks |
| 16 | [Multiple Worlds](16-multiple-worlds.md) | Two independent `World` instances ticking side by side |
| 17 | [Heightmap Blobs](17-heightmap-blobs.md) | Content-derived `BlobId`s via `UniqueHashGenerator`, plus inline and `BlobBuilder` `NativeBlobRef` Burst-job variants |

## Game samples

| # | Sample | Description |
|---|--------|-------------|
| 11 | [Snake](11-snake.md) | Complete grid-based game with input handling and recording/playback |
| 12 | [Feeding Frenzy Benchmark](12-feeding-frenzy-benchmark.md) | Performance benchmark comparing partition approaches and iteration styles |

## Running the samples

Open `Assets/Samples/Core/Main.unity` in Unity 6000.3+ and press Play. A `SampleCycler` lets you switch between samples at runtime. Each sample has its own composition root.

## Sample architecture: Bootstrap & CompositionRoot

Each sample uses a two-class pattern:

- **`Bootstrap`** — MonoBehaviour driving the Unity lifecycle. `Awake()` calls `CompositionRoot.Construct()` and runs the initializers; `Update()` / `LateUpdate()` invoke tickables and late tickables; `OnDestroy()` runs disposables.
- **`CompositionRootBase`** — abstract MonoBehaviour each sample subclasses. `Construct()` builds the `WorldBuilder`, creates systems, and returns four `List<Action>` callbacks (init, tick, late tick, dispose).

```csharp
// Simplified — each sample's composition root looks roughly like this:
public class MyCompositionRoot : CompositionRootBase
{
    public override void Construct(
        out List<Action> initializables,
        out List<Action> tickables,
        out List<Action> lateTickables,
        out List<Action> disposables)
    {
        var world = new WorldBuilder()
            .AddTemplate(MyEntity.Template)
            .Build();

        world.AddSystems(new ISystem[] { new MySystem() });

        initializables = new() { world.Initialize };
        tickables = new() { world.Tick };
        lateTickables = new() { world.LateTick };
        disposables = new() { world.Dispose };
    }
}
```

!!! note
    This pattern is a convenience for the samples. Trecs is unopinionated about application structure — it doesn't register MonoBehaviours, manage singletons, or hook into Unity's update loop. Use a DI framework (Reflex, Zenject, VContainer), plain MonoBehaviours, ScriptableObjects, or anything else. Trecs only requires that your code calls `world.Tick()`, `world.LateTick()`, and `world.Dispose()` at the right times.

## Shared utilities

`Common/` contains helpers shared across samples (sample code — not part of Trecs itself):

- **`RenderableGameObjectManager`** — pools and spawns Unity GameObjects for entities carrying `PrefabId` + `GameObjectId`, driven by `OnAdded` / `OnRemoved` observers
- **`IndirectRenderer`** — GPU-instanced indirect rendering for high entity counts (samples using `IndirectRenderable`)
- **`Bootstrap`** / **`CompositionRootBase`** — the lifecycle wiring above
- **`SampleUtil`** — primitive / material helpers
- **`DisposeCollection`** — `IDisposable` aggregator
- Common components and templates (`Position`, `Rotation`, `UniformScale`, `ColorComponent`, `PrefabId`, `GameObjectId`, `CommonTemplates.IndirectRenderable`, `CommonTemplates.RenderableGameObject`, etc.)

If you copy code from a sample, also copy its `Common/` dependencies.
