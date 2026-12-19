# Structural Changes

Add, remove, and partition-transition operations are **deferred** — queued during system execution and applied later at a submission boundary. This keeps component buffers and entity indices stable during iteration and enables safe parallel processing.

In the examples below, `World` is the `WorldAccessor` of a system, with the [permissions](../advanced/accessor-roles.md) of its phase.

## When submission happens

Submission drains the queued operations. The system runner calls it automatically at the end of every fixed update and at the end of `World.LateTick()` — see the [per-frame phase diagram](../core/systems.md#phase-diagram).

You can also trigger submission manually via `World.Submit()` (C# only; cannot be called while systems are executing).

## Deferred operations

### Add

```csharp
World.AddEntity<GameTags.Bullet>()
    .Set(new Position(pos))
    .Set(new Velocity(vel));
```

The entity is buffered and placed into storage on the next submission. `WorldAccessor.AddEntity<T>()` runs in Burst as well as C#, claims its stable `EntityHandle` immediately (accessible via `.Handle`), and checks at submission that every non-default component was set.

Both `WorldAccessor` and `ConcurrentWorld` enforce the same native role and `[VariableUpdateOnly]` rules for adds, removes, and moves (`Fixed` and `Unrestricted` accessors for simulation templates; `Variable`, `Input`, and `Unrestricted` accessors for `[VariableUpdateOnly]` templates).

### Remove

```csharp
// By stable handle (the canonical removal entry point)
entityHandle.Remove(World);

// From inside a system loop that has an aspect in hand
enemyAspect.Remove(World);

// Bulk by tag
World.RemoveEntitiesWithTags<GameTags.Bullet>();
```

### Partition transition (`SetTag` / `UnsetTag`)

Partition transitions mutate one tag at a time on an entity. The submitter resolves the new storage location from the entity's current tags plus the requested changes. Component values are copied across unchanged.

```csharp
// By stable handle
handle.SetTag<BallTags.Resting>(World);
handle.UnsetTag<BallTags.Active>(World);

// From inside an iteration callback that takes an EntityHandle parameter
entity.SetTag<BallTags.Resting>(World);
entity.UnsetTag<BallTags.Active>(World);

// From an aspect (source-generated, one overload per accessor type)
ball.SetTag<BallTags.Resting>(World);
ball.UnsetTag<BallTags.Active>(World);
```

**Which verb to use:**

- **`SetTag<T>`** is valid for any partition-variant tag — both shapes:
    - Presence/absence dimension (arity 1): turns the tag *on*.
    - Multi-variant dimension (arity ≥ 2): switches the active variant in that dimension while preserving other dimensions.
- **`UnsetTag<T>`** is valid **only** on presence/absence dimensions (arity 1). Multi-variant dimensions have no absent partition, so calling `UnsetTag` on one throws `InvalidOperationException` when checks are enabled. Switch multi-variant dimensions with `SetTag<T>`.

`SetTag<T>` is a no-op (and coalesced away) if the entity already has the requested tag.

On `EntityHandle` and `EntityIndex`, `Remove`, `SetTag<T>`, and `UnsetTag<T>` take `in ConcurrentWorld` (with implicit conversion from `WorldAccessor`), so the exact same call works on the main thread, in Burst struct systems, and inside jobs. See [Jobs & Burst](../performance/jobs-and-burst.md#concurrentworld).

## Same-frame coalescing

Multiple `SetTag` / `UnsetTag` calls on the same entity in a single submission **coalesce into one structural move**:

```csharp
// Two systems both touch the same fish in the same fixed tick.
fish.SetTag<MoveState.Running>(World);   // dimension A: switch to Running
fish.SetTag<FrenzyTags.Hungry>(World);   // dimension B: turn Hungry on
// Result: one move at submission applying both tag changes together.
```

Distinct partition dimensions stack freely. An entity can change variant in dimension A, turn dimension B on, and turn dimension C off in one submission — all three resolve to a single move.

## Conflict resolution

When the same entity has multiple operations queued in a single submission:

- **Remove always wins.** If an entity is queued for removal, any `SetTag` or `UnsetTag` queued for it in the same submission (whether before or after the remove) is silently dropped.
- **Same-dimension collisions.** Two `SetTag` / `UnsetTag` operations touching the same partition dimension on the same entity in one submission conflict. When `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled, this throws `TrecsException`; otherwise Trecs keeps the operation with the highest `Tag.Value` deterministically and logs an error.
- **Remove is idempotent.** Queuing the same remove twice is safe.
- **Cascading submission.** If an observer queues more changes during submission (for example, an `OnAdded` handler spawning a child), Trecs runs additional submission iterations until the queues drain — bounded by `WorldSettings.MaxSubmissionIterations` (default 10).

To react to submission boundaries, see [Entity Events — Frame Events](entity-events.md#frame-events).

## Deterministic submission

Trecs always sorts structural operations queued from Burst jobs (via [`ConcurrentWorld`](../performance/jobs-and-burst.md#concurrentworld)) before applying them, so submission order does not depend on worker-thread interleaving.
