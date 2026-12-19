# Entity Events

Entity events let systems and external code react to structural changes — entities added, removed, or moved between partitions. Callbacks fire during [submission](structural-changes.md#when-submission-happens), immediately after the queued changes are applied.

## Declarative callbacks in a system

Apply `[OnAdded]` or `[OnRemoved]` to a `[ForEachEntity]` method to run it for each matching entity added or removed during submission:

```csharp
[RunInBurst]
public partial class FishSystem : ISystem
{
    [OnAdded]
    [ForEachEntity(typeof(FrenzyTags.Fish))]
    static void OnFishAdded(in Position position, ref SpawnPoint spawnPoint) =>
        spawnPoint.Value = position.Value;

    [OnRemoved]
    [ForEachEntity(typeof(FrenzyTags.Fish))]
    static void OnFishRemoved(in TargetMeal targetMeal, WorldAccessor world)
    {
        if (targetMeal.Value.Exists(world))
            targetMeal.Value.Remove(world);
    }
}
```

- **Static callbacks** compile with Burst when `[RunInBurst]` is applied to the method or enclosing system (or `BurstByDefault = true` is set); otherwise they run in C#. All entities added to or removed from a group in one submission pass are processed in a single Burst call. Static callbacks can accept components, aspects (`in MyAspect`), `EntityIndex`, `EntityHandle`, `WorldAccessor`, `ConcurrentWorld`, `[PassThroughArgument]`, `[FromSingleEntity]` / `[FromGlobalEntity]` components, and `[FromWorld]` lookups, buffers, `EntityHandleBuffer`, or `GroupIndex`. They do not support `[GlobalIndex]`, set types, `NativeFactory`, or `[FromSingleEntity]` aspects (`TRECS132`).
- **Instance callbacks** always run in C# and have access to the system's managed fields.
- A single method can carry both `[OnAdded]` and `[OnRemoved]`, and `Priority` controls firing order (see [Priorities](#priorities)).

By default, a system registers its callbacks automatically right after `OnReady`, and they stay active for the lifetime of the world. To control registration lifetime manually — or to use `[OnAdded]` / `[OnRemoved]` outside a system — set `AutoRegister = false` and call the source-generated `Register[Method](WorldAccessor, ...)` method (passing any `[PassThroughArgument]` values). It returns an `EntityCallbackSubscription` that can be registered and disposed (`subscription.Dispose(World)`) from Burst as well as C#:

```csharp
[OnRemoved(AutoRegister = false)]
[ForEachEntity(typeof(FrenzyTags.Fish))]
static void OnFishRemoved(
    in Position position,
    [PassThroughArgument] NativeList<float3> deaths) =>
    deaths.Add(position.Value);

public void OnReady() => _sub = RegisterOnFishRemoved(World, _deaths);
```

For `OnMoved` events or scopes constructed dynamically at runtime, subscribe imperatively through `World.Events` as shown below.

## Imperative subscriptions (`World.Events`)

Build an imperative subscription in three parts: choose a **scope** (which entities to watch), an **event** (add, remove, or move), and a **handler**:

```csharp
World.Events
    .EntitiesWithTags<MyTag>()    // 1. scope
    .OnRemoved(OnEntityRemoved);  // 2. event + 3. handler
```

### Scopes

| Method | Matches |
|---|---|
| `EntitiesWithTags<...>()` | Entities whose tag set includes all listed tags |
| `EntitiesWithComponents<T...>()` | Entities whose template declares all listed components (up to 4) |
| `EntitiesWithTagsAndComponents<T...>(TagSet)` | Entities matching both the tags and components |
| `EntitiesInGroup(GroupIndex)` | Entities in one specific [group](../advanced/groups-and-tagsets.md) |
| `AllEntities()` | Every entity |

### Events

| Event | Trigger |
|-------|---------|
| `OnAdded` | Entities added to a matching group |
| `OnRemoved` | Entities removed from a matching group |
| `OnMoved` | Entities moved to a different partition (tag combination) |

### Handlers

Any class with a `WorldAccessor` can pass a `[ForEachEntity]` method as an event handler. Collect multiple subscriptions in a `DisposeCollection` (or `List<IDisposable>`) so they are disposed cleanly:

```csharp
public partial class RemoveCleanupHandler : IDisposable
{
    readonly DisposeCollection _disposables = new();

    public RemoveCleanupHandler(World world)
    {
        World = world.CreateAccessor(AccessorRole.Fixed);

        World.Events
            .EntitiesWithTags<FrenzyTags.Fish>()
            .OnRemoved(OnFishRemoved)
            .AddTo(_disposables);
    }

    WorldAccessor World { get; }

    [ForEachEntity]
    void OnFishRemoved(in TargetMeal targetMeal)
    {
        if (targetMeal.Value.Exists(World))
            targetMeal.Value.Remove(World);
    }

    public void Dispose() => _disposables.Dispose();
}
```

Aspects work in event handlers as well:

```csharp
public partial class CleanupHandlers : IDisposable
{
    readonly RenderableGameObjectManager _goManager;
    readonly DisposeCollection _disposables = new();

    public CleanupHandlers(World world, RenderableGameObjectManager goManager)
    {
        World = world.CreateAccessor(AccessorRole.Variable);
        _goManager = goManager;

        World.Events
            .EntitiesWithTags<SampleTags.Prey>()
            .OnRemoved(OnPreyRemoved)
            .AddTo(_disposables);
    }

    WorldAccessor World { get; }

    [ForEachEntity]
    void OnPreyRemoved(in Prey prey)
    {
        var go = _goManager.Resolve(prey.GameObjectId);
        UnityEngine.Object.Destroy(go);
    }

    public void Dispose() => _disposables.Dispose();

    partial struct Prey : IAspect, IRead<GameObjectId, ApproachingPredator> { }
}
```

Component values remain readable inside `OnRemoved` callbacks even though the entity is already logically removed — Trecs parks removed entities contiguously at the tail of each backing buffer (past the live count) until all removal callbacks finish.

When the components you need are not known at compile time, subscribe with a range callback `(group, indices)` and read via `EntityIndex.Component<T>()`:

```csharp
World.Events
    .EntitiesWithTags<MyTag>()
    .OnRemoved((group, indices) =>
    {
        for (int i = indices.Start; i < indices.End; i++)
        {
            var entityIndex = new EntityIndex(i, group);
            ref readonly var health = ref entityIndex.Component<Health>(World).Read;
            // ...
        }
    });
```

Inside `OnRemoved`, `EntityHandle.Exists(World)` returns `false` (reflecting liveness), while `entityIndex.ToHandle(World)` still resolves the removed entity's handle. Always guard cross-entity cleanup with `Exists(World)`. Note also that you cannot schedule jobs while submission is running (doing so from an entity callback throws `InvalidOperationException`), though `TrecsList` and `TrecsDictionary` allocations and disposals are allowed via `WorldAccessor`.

## Priorities

Call `WithPriority(int)` before `OnAdded`, `OnRemoved`, or `OnMoved` (or pass `Priority = ...` on `[OnAdded]` / `[OnRemoved]`) to control firing order on the same scope. Higher values run later; the default is `0`:

```csharp
World.Events
    .EntitiesWithTags<GameTags.Bullet>()
    .WithPriority(10)
    .OnRemoved(OnBulletRemoved);
```

Declarative `[OnAdded]` / `[OnRemoved]` callbacks and imperative `World.Events` observers share a single per-group priority-ordered registry (ordered by priority, then registration order). `OnMoved` observers maintain their own priority order.

## Disposing subscriptions

Imperative `World.Events` subscriptions implement `IDisposable`. Dispose them before the world is disposed to avoid undisposed-subscription warnings:

```csharp
var sub = World.Events
    .EntitiesWithTags<GameTags.Bullet>()
    .OnRemoved(OnBulletRemoved);
// ...
sub.Dispose();
```

`DisposeCollection` in the examples above is a small helper in the samples, not part of Trecs core; a `List<IDisposable>` works just as well. Auto-registered system callbacks and `EntityCallbackSubscription` handles are cleaned up automatically when the world is disposed.

## Cascading structural changes from callbacks

Callbacks may queue further structural changes (for example, an `OnRemoved` handler removing a dependent entity or an `OnAdded` handler spawning a child). Submission loops until the queue is empty or reaches `WorldSettings.MaxSubmissionIterations` (default `10`). Exceeding that limit throws a `TrecsException` (`"possible circular submission detected"`) when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled.

## Frame events

Beyond per-entity events, `World.Events` exposes lifecycle hooks aligned with the [per-frame phase diagram](../core/systems.md#phase-diagram):

| Event | Fires when |
|---|---|
| `OnVariableUpdateStarted` | At the start of every `World.Tick()`, after `VariableDeltaTime` updates. |
| `OnFixedUpdateStarted` | At the start of each fixed-update step (zero or more times per `Tick()`). |
| `OnInputsApplied` | Inside each fixed step, after queued `AddInput<T>` values are written onto their target entities. |
| `OnSubmissionStarted` | At the start of every `Submit()` call (end of each fixed step, end of `LateTick()`, or manual `Submit()`). |
| `OnSubmissionCompleted` | After submission finishes applying at least one queued structural change. |
| `OnFixedUpdateCompleted` | At the end of each fixed-update step. |
| `OnVariableUpdateCompleted` | At the end of every `World.LateTick()`, after the final submission of the frame. |
| `OnDeserializeStarted` | Immediately before a snapshot or recording loads into the world. |
| `OnDeserializeCompleted` | Immediately after a snapshot or recording finishes loading. |
| `OnFixedPauseChanged` | When `WorldAccessor.FixedIsPaused` toggles (passes `bool`). |
| `OnShutdown` | During `World.Dispose()`, after `RemoveAllEntities` and system `OnShutdown` hooks run, before infrastructure teardown. |

Each imperative frame event takes an `Action` (with optional `int priority`) and returns `IDisposable`:

```csharp
var sub = World.Events.OnSubmissionCompleted(() => Debug.Log("Submission complete"));
// ...
sub.Dispose();
```

A handler may subscribe to a different event while executing; subscribing to the event currently being dispatched throws `InvalidOperationException` when safety checks are enabled.

### Declarative frame hooks in a system

Systems can subscribe to frame events directly by placing the matching attribute on a parameterless instance method (`[OnSubmissionStarted]`, `[OnSubmissionCompleted]`, `[OnDeserializeStarted]`, `[OnDeserializeCompleted]`, `[OnFixedUpdateStarted]`, `[OnFixedUpdateCompleted]`, `[OnVariableUpdateStarted]`, `[OnVariableUpdateCompleted]`, or `[OnInputsApplied]`):

```csharp
// From Sample 15 — Reactive Events
[RunInBurst]
public partial struct BubblePeakTrackerSystem : ISystem
{
    [OnSubmissionCompleted]
    void OnSubmitted()
    {
        ref var stats = ref World.GlobalComponent<GameStats>().Write;
        if (stats.AliveCount > stats.PeakAliveCount)
            stats.PeakAliveCount = stats.AliveCount;
    }
}
```

- `OnFixedPauseChanged` has no attribute because it takes a `bool` argument, and `OnShutdown` is handled by `ISystem.OnShutdown()`.
- Invalid hook signatures (static, generic, non-void, or parameterized methods) are rejected at compile time with `TRECS135`.
- Because hook methods are instance methods, struct systems preserve changes to their fields across invocations, and hooks compile with Burst under the same `[RunInBurst]` / `BurstByDefault` rules as `Execute`.
- A method may carry multiple hook attributes, and `Priority` orders it alongside imperative `World.Events` subscribers for the same event.
- Hooks auto-register after `OnReady`. With `AutoRegister = false`, call the generated `Register[Method]()` (usable from Burst as well as C#) to register all `AutoRegister = false` attributes on that method; it returns an `EntityCallbackSubscription` that can be unregistered via `Dispose(World)`.
