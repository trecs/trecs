# OOP Integration

Trecs is a pure ECS framework, but Unity games need GameObjects, MonoBehaviours, and other managed objects. A three-layer architecture bridges ECS and non-ECS code cleanly.

## The three layers

```
┌─────────────────────────────────────────┐
│  Layer 1: external state → ECS          │
│  MonoBehaviours, services, Unity APIs   │
│  → Funnel external state via AddInput   │
└─────────────┬───────────────────────────┘
              │ AddInput()
┌─────────────▼───────────────────────────┐
│  Layer 2: Pure ECS (Simulation)         │
│  Systems, components, templates         │
│  No Unity APIs, fully deterministic     │
└─────────────┬───────────────────────────┘
              │ Read components
┌─────────────▼───────────────────────────┐
│  Layer 3: ECS → Non-ECS (Output)        │
│  Sync transforms, spawn GameObjects     │
│  Presentation-phase systems             │
└─────────────────────────────────────────┘
```

## Layer 1: external state → ECS

The simulation must never read non-deterministic external state directly — that breaks record/replay, because a replayed run would re-sample different values. Instead, an `Input`-phase system captures that state each frame and funnels it through [`AddInput`](../core/input-system.md). The framework records whatever is funneled in, so replay feeds the simulation identical values.

This applies to *any* external, non-deterministic source — not just button presses: the cursor's world position, a network message, a sensor reading, or the transform of a GameObject driven by non-ECS code. For example, projecting the cursor onto the ground each frame (which depends on the camera and screen — state the simulation can't see) and handing the player that world point as an aim target:

```csharp
[ExecuteIn(SystemPhase.Input)]
public partial class AimInputSystem : ISystem
{
    readonly Camera _camera;

    public AimInputSystem(Camera camera) => _camera = camera;

    public void Execute()
    {
        if (!World.Query().WithTags<GameTags.Player>().TrySingleHandle(out var player))
            return;

        var ray = _camera.ScreenPointToRay(UnityEngine.Input.mousePosition);
        new Plane(Vector3.up, 0f).Raycast(ray, out var dist);
        player.AddInput(World, new AimInput { Target = (float3)ray.GetPoint(dist) });
    }
}
```

Among system phases, `Input`-phase systems are the only place `AddInput` is allowed (standalone `AccessorRole.Unrestricted` accessors are also permitted); `Input` systems run just-in-time before each fixed step so the simulation reads a stable input snapshot.

## Layer 2: pure ECS

Simulation systems contain only ECS logic — no `GameObject`, `MonoBehaviour`, or `UnityEngine` APIs:

```csharp
public partial class MovementSystem : ISystem
{
    [ForEachEntity(typeof(GameTags.Player))]
    void Execute(in PlayerView player)
    {
        player.Position += player.Velocity * World.DeltaTime;
    }
}
```

This layer is fully deterministic and can be recorded / replayed.

## Layer 3: output bridge

Variable-update systems sync ECS state out to GameObjects:

```csharp
[ExecuteIn(SystemPhase.Presentation)]
public partial class GameObjectSyncSystem : ISystem
{
    readonly RenderableGameObjectManager _goManager;

    public GameObjectSyncSystem(RenderableGameObjectManager goManager) =>
        _goManager = goManager;

    [ForEachEntity(MatchByComponents = true)]
    void Execute(in Position pos, in Rotation rot, in GameObjectId id)
    {
        var go = _goManager.Resolve(id);
        go.transform.position = (Vector3)pos.Value;
        go.transform.rotation = rot.Value;
    }
}
```

Note that `RenderableGameObjectManager` and `GameObjectId` are not part of Trecs core — they are sample helpers under `Common/Scripts/`. You can copy them into your project or build your own mapping between ECS entities and non-ECS objects.

### Spawning and despawning GameObjects

Use declarative [`[OnAdded]` / `[OnRemoved]`](../entity-management/entity-events.md) system callbacks (or imperative `World.Events` observers) to manage GameObject lifecycles reactively, and handle `OnDeserializeStarted` / `OnDeserializeCompleted` so GameObjects stay synchronized across snapshot restores and timeline scrubbing:

```csharp
public partial class EnemyGameObjectManager : IDisposable
{
    readonly RenderableGameObjectManager _goManager;
    readonly DisposeCollection _disposables = new();

    public EnemyGameObjectManager(World world, RenderableGameObjectManager goManager)
    {
        World = world.CreateAccessor(AccessorRole.Variable);
        _goManager = goManager;

        World.Events.EntitiesWithTags<GameTags.Enemy>()
            .OnRemoved(OnEnemyRemoved)
            .AddTo(_disposables);
    }

    WorldAccessor World { get; }

    [ForEachEntity]
    void OnEnemyRemoved(in GameObjectId id)
    {
        var go = _goManager.Resolve(id);
        UnityEngine.Object.Destroy(go);
    }

    public void Dispose() => _disposables.Dispose();
}
```

`Common/Scripts/RenderableGameObjectManager.cs` in the samples implements this full pattern — including `OnDeserializeStarted` / `OnDeserializeCompleted` rebuild hooks — generalized over `PrefabId` so a single observer spawns and pools GameObjects for every template extending `RenderableGameObject`. (`DisposeCollection` and `.AddTo` are sample helpers under `Common/Scripts/`.)

## Why this separation matters

- **Determinism** — Layer 2 has no external dependencies, enabling recording and replay.
- **Testability** — pure ECS logic can be tested without Unity.
- **Portability** — simulation code doesn't depend on specific rendering or input systems.
- **Clarity** — each layer has a single responsibility.
