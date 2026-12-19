# 15 — Reactive Events

Subscribe to entity add, remove, and move events — either imperatively via `WorldAccessor.Events` or declaratively with `[OnAdded]` / `[OnRemoved]` / `[OnSubmissionCompleted]` on a system — so side effects (logging, VFX, GameObject cleanup, stat counters) run reactively instead of by polling.

**Source:** `com.trecs.core/Samples~/Tutorials/15_ReactiveEvents/`

## What it does

A spawner adds a new `Bubble` entity every 0.3s. Each entity has a companion `GameObject` spawned reactively by `RenderableGameObjectManager` (in `Common/`). A lifetime system removes bubbles whose timer runs out. Two observers react to those lifecycle changes:

- **`GameStatsUpdater`** (imperative `World.Events` observer) subscribes to `OnAdded` and `OnRemoved` for the `Bubble` tag and updates live, total-spawned, and total-removed counters on a global component.
- **`BubblePeakTrackerSystem`** (declarative Burst `partial struct` system with no `Execute()`) uses `[OnRemoved]` and `[OnSubmissionCompleted]` to track the highest pop height and peak live bubble count inside Burst.

This sample shows both subscription styles side by side. The GameObject pool sitting alongside it (in `Common/`) is a real-world example of the imperative style at the framework-helper level.

## The three pieces

```csharp
public partial class GameStatsUpdater : IDisposable
{
    readonly DisposeCollection _disposables = new(); // sample helper — supply your own IDisposable container

    public GameStatsUpdater(World world)
    {
        World = world.CreateAccessor(AccessorRole.Fixed);

        World
            .Events.EntitiesWithTags<SampleTags.Bubble>()   // 1. scope
            .OnAdded(OnBubbleAdded)                         // 2. handlers
            .OnRemoved(OnBubbleRemoved)
            .AddTo(_disposables);                           // 3. lifetime
    }

    WorldAccessor World { get; }

    [ForEachEntity]
    void OnBubbleAdded(in Position position)
    {
        ref var stats = ref World.GlobalComponent<GameStats>().Write;
        stats.AliveCount++;
        stats.TotalSpawned++;
    }

    [ForEachEntity]
    void OnBubbleRemoved(in Position position)
    {
        ref var stats = ref World.GlobalComponent<GameStats>().Write;
        stats.AliveCount--;
        stats.TotalRemoved++;
    }

    public void Dispose() => _disposables.Dispose();
}
```

GameObject destruction is handled separately by `RenderableGameObjectManager` (in `Common/`), which subscribes to its own `OnAdded` / `OnRemoved` for entities carrying `PrefabId` + `GameObjectId` and spawns or pools the `GameObject` behind the scenes. This sample's observer is only concerned with the stats counters.

**1. Scope** — `Events.EntitiesWithTags<T>()` picks which entities to observe. Also available: `EntitiesWithComponents<T>()`, `EntitiesWithTagsAndComponents<T>(TagSet)`, `EntitiesInGroup(group)`, and `AllEntities()`.

**2. Handlers** — `OnAdded`, `OnRemoved`, `OnMoved` attach `[ForEachEntity]` methods. The source generator emits per-entity iteration and reads the requested components from the entity's component buffers. The handler sees one entity at a time.

**3. Lifetime** — the subscription returns an `IDisposable`. `.AddTo(_disposables)` parks it in a collection disposed when the handler class is disposed.

## Reading components in `OnRemoved`

Events fire during submission, and each entity's component data is still readable — including in `OnRemoved`, because removed entities are parked at the end of the backing array (past the active count) until submission completes. Declare the components you need as `in` / `ref` parameters on your `[ForEachEntity]` method and the source generator wires them up:

```csharp
[ForEachEntity]
void OnBubbleRemoved(in GameObjectId id) { /* cleanup uses `id` */ }
```

That's what makes `OnRemoved` the right place to dispose external resources keyed off entity data — the mapping from entity to GameObject, heap pointer, handle, etc. is still available at the moment of removal.

## Declarative Burst callbacks on a system

When an event handler only touches unmanaged ECS data, you can declare it directly on a `[RunInBurst] partial struct` system using `[OnAdded]`, `[OnRemoved]`, `[OnMoved]`, or a frame-event attribute such as `[OnSubmissionCompleted]`. The source generator wires up the subscriptions automatically and runs the callbacks in Burst — and because `ISystem.Execute()` is optional, a purely reactive system does not need an empty `Execute()` method:

```csharp
[RunInBurst]
public partial struct BubblePeakTrackerSystem : ISystem
{
    [OnRemoved]
    [ForEachEntity(typeof(SampleTags.Bubble))]
    static void OnBubbleRemoved(
        in Position position,
        [FromGlobalEntity] ref GameStats stats
    )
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

## When to use reactive events

- Entities owning external resources — GameObjects, audio sources, particle systems, native handles, managed pointers — that need explicit cleanup on removal (imperative `World.Events`).
- Global counters, analytics, or reactive simulation bookkeeping that should update on population changes without polling every frame (declarative `[OnAdded]` / `[OnRemoved]` on a system, optionally Burst-compiled).
- Logging or debugging: trace when specific templates appear and disappear.

For intra-ECS reactions that only need to run once per tick, a normal system or init hook is often enough — use declarative callbacks when reacting directly to structural changes, and imperative `World.Events` observers when crossing the ECS/external boundary.

## Frame events

Beyond per-entity events, `Events` exposes frame-level callbacks (with matching declarative attributes on systems): `OnSubmissionStarted`, `OnSubmissionCompleted`, `OnFixedUpdateStarted`, `OnFixedUpdateCompleted`, `OnVariableUpdateStarted`, `OnVariableUpdateCompleted`, `OnInputsApplied`, `OnFixedPauseChanged`, and `OnShutdown`. See [Entity Events — Frame Events](../entity-management/entity-events.md#frame-events) for the full list.

## Concepts introduced

- **`Events.EntitiesWithTags<T>()`** — imperative scope builder for entity lifecycle subscriptions
- **`OnAdded` / `OnRemoved` / `OnMoved`** — observers that fire during submission
- **`[OnRemoved]` / `[OnSubmissionCompleted]` on a `[RunInBurst] partial struct` system** — declarative, Burst-compiled event handlers with no `Execute()` method required
- **`[ForEachEntity]` on handlers** — source-generated per-entity iteration with component access in the method signature
- **`DisposeCollection.AddTo`** — conventional lifetime management for subscription disposables (the `DisposeCollection` type is a sample helper; supply your own `IDisposable` container in a real project)
