# Entities

Entities are lightweight identifiers that group components together.

## EntityHandle

`EntityHandle` is the stable reference to an entity. It survives [structural changes](../entity-management/structural-changes.md), so use it whenever you need a long-lived reference (e.g. on a component, on a managed object, or across frames).

You typically obtain a handle from one of these entry points:

```csharp
// At creation time
EntityHandle handle = World.AddEntity<MyTag>()
    .Set(new Position(float3.zero))
    .Handle;

// From inside an aspect query (extension method on IAspect)
EntityHandle preyHandle = prey.Handle(World);

// From a query iterator
foreach (EntityHandle h in World.Query().WithTags<GameTags.Enemy>().Handles())
{
    // ...
}

// As a [ForEachEntity] parameter
[ForEachEntity(MatchByComponents = true)]
void Execute(ref Position pos, EntityHandle handle)
{
    // ...
}
```

`EntityHandle` also provides `EntityHandle.Null`, `IsNull`, `Exists(world)`, `ToIndex(world)`, `TryToIndex(world, out var index)`, and `IComparable<EntityHandle>`.

## Creating entities

Entities are created via `WorldAccessor.AddEntity()` (which works in both C# and Burst on the main thread) and exposes a fluent `EntityInitializer` for setting component values:

```csharp
World.AddEntity<SampleTags.Spinner>()
    .Set(new Rotation(quaternion.identity))
    .Set(new GameObjectId(42));
```

The tag selects which template to spawn — Trecs looks up the template registered with that identity tag.

The stable handle is available before the next [submission](../entity-management/structural-changes.md):

```csharp
EntityHandle handle = World.AddEntity<MyTag>()
    .Set(new Position(float3.zero))
    .AssertComplete()
    .Handle;
```

`.AssertComplete()` is optional. It verifies that every non-optional template field has been set; the same check runs at submission (when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled and `TRECS_IS_PROFILING` is not defined), so calling it on `AddEntity` surfaces missing fields earlier.

## Creating entities in jobs

Entities can also be created from Burst jobs via [`ConcurrentWorld`](../performance/jobs-and-burst.md#concurrentworld). There are two forms depending on whether you need the handle afterward.

**Pre-reserved handles** — use when the caller needs to track the entity after the add (subsequent move, remove, or component lookup by handle):

```csharp
// On the main thread, before scheduling the job:
using var refs = World.ReserveEntityHandles(count, Allocator.TempJob);

// In the job:
world.AddEntity<MyTag>(sortKey: (uint)i, refs[i]);
```

**Fire-and-forget** — use when the caller doesn't need a handle (particles, projectiles, or entities queried by tag later). Skip `ReserveEntityHandles` entirely:

```csharp
// In the job — no main-thread setup, no NativeArray to thread through:
world.AddEntity<MyTag>(sortKey: (uint)i)
    .Set(new MyComponent { Value = 42 });
```

The submitter claims an `EntityHandle` for each fire-and-forget add on the main thread *after* the deterministic sort runs, so ID assignment follows sort-key order rather than worker-thread arrival order. The entity is still addressable by tag or query after [submission](../entity-management/structural-changes.md) — the caller simply doesn't receive a handle at the add site. The returned `AnonymousEntityInitializer` exposes only `.Set<T>()` (no `.Handle` property), reflecting that contract.

The two forms compose freely in the same job — mix them per call site based on whether you need the handle.

## Removing entities

```csharp
entityHandle.Remove(World);

// Inside an aspect iteration callback, the bound entity removes itself:
entity.Remove(World);

// Remove every entity matching a tag combination
World.RemoveEntitiesWithTags<SampleTags.Sphere>();
World.RemoveEntitiesWithTags<BallTags.Ball, BallTags.Active>();
```

Removal is **deferred** — the entity disappears at the next [submission](../entity-management/structural-changes.md).

## Accessing entity data

### Aspects (preferred)

Aspects are the primary entity-access API in Trecs — bundled component views with auto-generated read/write properties. Most systems read and mutate entity data through an aspect passed to `[ForEachEntity]`:

```csharp
partial struct FishView : IAspect, IRead<Velocity>, IWrite<Position> { }

[ForEachEntity(typeof(FrenzyTags.Fish))]
void Execute(in FishView fish)
{
    fish.Position += fish.Velocity * World.DeltaTime;
}
```

See [Aspects](../data-access/aspects.md) for the full reference, including manual queries and multi-interface aspects.

### Operating on an entity via its handle

When you have an `EntityHandle` you can read components and perform structural changes directly on it, taking the `WorldAccessor` as an argument:

```csharp
// Component access
ref Position pos = ref handle.Component<Position>(World).Write;
ref readonly Velocity vel = ref handle.Component<Velocity>(World).Read;

// Safe access — false if the entity no longer exists or lacks the component
if (handle.TryComponent<Velocity>(World, out var velAccessor))
{
    // ...
}

// Structural and input operations
handle.Remove(World);
handle.SetTag<BallTags.Resting>(World);    // partition transition (turn tag on / switch variant)
handle.UnsetTag<BallTags.Active>(World);   // partition transition (presence/absence dimension only)
handle.AddInput<TInput>(World, value);     // queue an input component (Input phase or Unrestricted role)
```

You can also receive an `EntityHandle` directly as a `[ForEachEntity]` parameter (typically alongside an aspect for the component data), or from a query terminator:

```csharp
[ForEachEntity(typeof(GameTags.Enemy))]
void Execute(in EnemyView enemy, EntityHandle entity)
{
    if (enemy.Health <= 0) entity.Remove(World);
}

// Single-entity terminator returns an EntityHandle
EntityHandle player = World.Query().WithTags<GameTags.Player>().SingleHandle();

// Multi-entity iterator yields a handle per match
foreach (var e in World.Query().WithTags<GameTags.Enemy>().Handles()) { /* ... */ }
```

## Counting entities

```csharp
int total       = World.CountAllEntities();
int spinners    = World.CountEntitiesWithTags<SampleTags.Spinner>();
int activeBalls = World.CountEntitiesWithTags<BallTags.Ball, BallTags.Active>();
int inGroup     = World.CountEntitiesInGroup(group);
```
