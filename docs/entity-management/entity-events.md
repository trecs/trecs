# Entity Events

Entity events let a service react to structural changes — entities added, removed, or moved between partitions. Observer callbacks fire during [submission](structural-changes.md#when-submission-happens), after the queued change has been applied.

## Callbacks in a system

Put `[OnAdded]` or `[OnRemoved]` on a `[ForEachEntity]` method of a system. The method then runs once for each entity of the event that matches its criteria:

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
    static void OnFishRemoved(in TargetMeal targetMeal, in NativeWorldAccessor world)
    {
        if (targetMeal.Value.Exists(world))
            targetMeal.Value.Remove(world);
    }

    public void Execute() { }
}
```

A **static** method runs in Burst with `[RunInBurst]` on it or on the system, else in C#. It takes what it needs of the world as parameters, as a [`[WrapAsJob]`](../performance/jobs-and-burst.md) method does: components, `EntityIndex`, `EntityHandle`, `NativeWorldAccessor`, `[FromWorld]` lookups and buffers, `[FromSingleEntity]` and `[FromGlobalEntity]` components. All entities that one submission adds to a group are one call into Burst.

An **instance** method runs in C#, with access to the fields of the system.

A method can have both attributes. `Priority` sets the order, as [below](#priorities).

The system registers its callbacks after `OnReady`, for as long as the world lives. To register one yourself, set `AutoRegister = false` and call the generated `Register[Method]`. It takes the `World` and the `[PassThroughArgument]` parameters of the method. It returns an `EntityCallbackSubscription`: `Dispose(World)` unregisters it, and without that it lasts as long as the world. Burst code can register and dispose a callback that runs in Burst:

```csharp
[OnRemoved(AutoRegister = false)]
[ForEachEntity(typeof(FrenzyTags.Fish))]
static void OnFishRemoved(in Position position, [PassThroughArgument] in NativeList<float3> deaths) =>
    deaths.Add(position.Value);

public void OnReady() => RegisterOnFishRemoved(World, _deaths);
```

Outside a system, and for `OnMoved`, subscribe by hand, as follows.

## Anatomy of a subscription

Build a subscription in three parts: pick the **scope** (which entities to watch), the **event** (add / remove / move), and a **handler**:

```csharp
World.Events
    .EntitiesWithTags<MyTag>()    // 1. scope
    .OnRemoved(OnEntityRemoved);  // 2. event   (3. handler)
```

### Scopes

A scope picks which entities the subscription watches:

| Method | Matches |
|---|---|
| `EntitiesWithTags<...>()` | Entities whose tag set includes all of the given tags |
| `EntitiesWithComponents<T...>()` | Entities whose template declares all of the given components (up to 4 type parameters) |
| `EntitiesWithTagsAndComponents<T...>(TagSet)` | Entities matching both the given tags and the given components |
| `EntitiesInGroup(GroupIndex)` | Entities in one specific [group](../advanced/groups-and-tagsets.md) |
| `AllEntities()` | Every entity |

### Events

| Event | Trigger |
|-------|---------|
| `OnAdded` | Entities that match the scope after a structural change |
| `OnRemoved` | Entities removed from matching scope |
| `OnMoved` | Entities that changed partition (tag combination) |

### Handlers

A `[ForEachEntity]` method can be the handler. Any class that has access to a `WorldAccessor` can subscribe. Use a `DisposeCollection` when managing multiple subscriptions:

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

All `[ForEachEntity]` features are supported on event handlers, including aspects:

```csharp
public partial class CleanupHandlers : IDisposable
{
    readonly RenderableGameObjectManager _goManager;
    readonly DisposeCollection _disposables = new();

    public CleanupHandlers(World world, RenderableGameObjectManager goManager)
    {
        World = world.CreateAccessor(AccessorRole.Fixed);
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

Components read inside `OnRemoved` are still valid even though the callback fires *after* removal — removed entities are parked at the end of the backing array (past the active count), so the buffers haven't been cleared. Removed components are contiguous in memory, which is cache-friendly for cleanup.

Beyond `[ForEachEntity]` parameters, you can also read removed entity data dynamically via `EntityIndex.Component<T>()`. This is useful when the set of components you need isn't known at compile time:

```csharp
World.Events
    .EntitiesWithTags<MyTag>()
    .OnRemoved((group, indices) =>
    {
        for (int i = indices.Start; i < indices.End; i++)
        {
            var entityIndex = new EntityIndex(i, group);
            var health = entityIndex.Component<Health>(World).Read;
            // ...
        }
    });
```

Note that `EntityHandle.Exists()` returns `false` for removed entities during the callback — it reflects liveness, not data accessibility. Guard cross-entity cleanup with `Exists()` as usual to avoid operating on already-removed entities.

## Priorities

Call `WithPriority(int)` before `OnAdded` / `OnRemoved` / `OnMoved` to control firing order across observers on the same scope (higher = later; default `0`):

```csharp
World.Events
    .EntitiesWithTags<GameTags.Bullet>()
    .WithPriority(10)
    .OnRemoved(OnBulletRemoved);
```

`[OnAdded]` and `[OnRemoved]` callbacks and `World.Events` observers share one order for each group: by priority, then by registration. `OnMoved` observers have their own.

## Disposing subscriptions

Subscription objects implement `IDisposable`. Dispose to unregister the handler.

```csharp
var sub = World.Events
    .EntitiesWithTags<GameTags.Bullet>()
    .OnRemoved(OnBulletRemoved);
// ...
sub.Dispose();
```

The `DisposeCollection` used in the examples above is a small helper defined in the samples — Trecs core doesn't ship it. A `List<IDisposable>` walked in `Dispose()` works just as well.

## Cascading structural changes from callbacks

A callback can itself queue structural changes — e.g. an `OnRemoved` handler that removes a follower, or an `OnAdded` handler that spawns a child. Trecs keeps processing the queue until empty or until `WorldSettings.MaxSubmissionIterations` (default 10) is reached. Hitting the cap throws `"possible circular submission detected"` in debug/editor builds.

## Frame events

Separate from the per-entity events, `World.Events` exposes lifecycle hooks for the simulation loop and for snapshot / recording loads. The trigger times below align with the [per-frame phase diagram](../core/systems.md#phase-diagram):

| Event | Fires when |
|---|---|
| `OnVariableUpdateStarted` | At the start of every `World.Tick()`, after `VariableDeltaTime` has been updated. |
| `OnFixedUpdateStarted` | At the start of each fixed-update step (zero or more times per `Tick()`, depending on catch-up). |
| `OnInputsApplied` | Inside each fixed step, after queued `AddInput<T>` values have been written onto their target entities (typically the global entity, but any entity is valid). |
| `OnSubmissionStarted` | Submission is about to run. Fires at the start of every `Submit()` call — at the end of each fixed step, at the end of `World.LateTick()`, and on any manual `World.Submit()`. |
| `OnSubmissionCompleted` | Submission finished — all queued structural changes applied. Only fires when at least one structural change was processed. |
| `OnFixedUpdateCompleted` | At the end of each fixed-update step. |
| `OnVariableUpdateCompleted` | At the end of every `World.LateTick()`, after the final submission for the frame. |
| `OnDeserializeStarted` | A snapshot or recording is about to load into the world. |
| `OnDeserializeCompleted` | A snapshot or recording has finished loading. |
| `OnFixedPauseChanged` | `WorldAccessor.FixedIsPaused` just toggled. Callback receives the new value (`Action<bool>`). |
| `OnShutdown` | During `World.Dispose()`, after `RemoveAllEntities` and system `OnShutdown` hooks have run but before infrastructure teardown. Use this to dispose event subscriptions from non-system code. |

Each takes an `Action` (or `Action, int priority` for ordering) and returns `IDisposable`. Dispose to unsubscribe.

```csharp
var sub = World.Events.OnSubmissionCompleted(() => Debug.Log("Submission complete"));
// ...
sub.Dispose();
```

A handler can subscribe to another event while it runs. Subscribing to the event that is running asserts.

### Hooks in a system

A system takes a frame event with an attribute of the same name on an instance method without parameters: `[OnSubmissionStarted]`, `[OnSubmissionCompleted]`, `[OnDeserializeStarted]`, `[OnDeserializeCompleted]`, `[OnFixedUpdateStarted]`, `[OnFixedUpdateCompleted]`, `[OnVariableUpdateStarted]`, `[OnVariableUpdateCompleted]` and `[OnInputsApplied]`. `OnFixedPauseChanged` has no attribute, because it passes a value. `OnShutdown` has `ISystem.OnShutdown`.

```csharp
partial class HealthBarSystem : ISystem
{
    [OnDeserializeCompleted]
    void SnapAll() => _stamp++;
}
```

The method runs on the system, so a struct system keeps its state. In a struct system it runs in Burst where `Execute` does. A method can have several of these attributes. `Priority` orders the hook among the `World.Events` observers of the same event, as for entity events.

The system registers its hooks after `OnReady`, for as long as the world lives. With `AutoRegister = false`, call the generated `Register[Method]()`, also from Burst. It registers the events of the method that have `AutoRegister = false`, and returns an `EntityCallbackSubscription`: `Dispose(World)` unregisters it.
