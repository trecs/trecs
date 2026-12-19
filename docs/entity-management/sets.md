# Sets

A set is a lightweight sparse subset of entities: an entity is either a member of the set or it is not. Sets are independent of an entity's components and tags, and iteration visits only the members.

## Defining a set

```csharp
public struct HighlightedParticle : IEntitySet { }
```

To restrict membership to entities carrying specific tags, use the generic form (`IEntitySet<T1>` through `IEntitySet<T1, T2, T3, T4>`). Adding an entity without those tags throws when safety checks are enabled:

```csharp
public struct EatingFish : IEntitySet<FrenzyTags.Fish> { }
```

## Registering sets

```csharp
new WorldBuilder()
    .AddSet<HighlightedParticle>()
    .AddSet<SelectedEntities>()
    // ...
```

## Adding, removing, and clearing

All set access goes through `World.Set<T>()` (or `World.Set(SetId)` for dynamic lookups), which works in Burst on the main thread as well as in C# and exposes three timing modes:

| Call shape | Timing | Description |
|---|---|---|
| `.DeferredAdd` / `.DeferredRemove` / `.DeferredClear` | Submission-deferred | Queued; applied at the next `Submit()` |
| `.Write` | Synchronous | Read/write view (main thread, syncs outstanding jobs) |
| `.Read`  | Synchronous | Read-only view (main thread, syncs outstanding writers) |

All set mutations (both immediate and deferred) require a `Fixed` or `Unrestricted` accessor; `Variable`-role systems (`Presentation`) can read sets but cannot modify them.

### Deferred

Queued during system execution; applied at the next submission. Safe during iteration:

```csharp
World.Set<HighlightedParticle>().DeferredAdd(particle.Handle(World));
World.Set<HighlightedParticle>().DeferredRemove(particle.Handle(World));
World.Set<HighlightedParticle>().DeferredClear();
```

A queued `DeferredClear()` **supersedes** any `DeferredAdd` / `DeferredRemove` queued for the same set in the same submission, regardless of call order. For sequential semantics within a single frame ("clear, then add these"), use the immediate APIs below.

From a Burst job, `ConcurrentWorld.Set<T>()` returns a `DeferredSetAccessor<T>` with the same `DeferredAdd` / `DeferredRemove` / `DeferredClear` methods. For non-deferred mutations from jobs, use a `SetCommandBuffer<T>` instead — see the [immediate section below](#immediate).

### Immediate

`Set<T>().Write` returns a synced view; its `Add` / `Remove` / `Clear` take effect right away. The sync runs once at acquisition, so cache the view for tight loops.

```csharp
// Main thread — via SetWrite<T>
var highlighted = World.Set<HighlightedParticle>().Write;
highlighted.Add(handle);
highlighted.Remove(handle);
highlighted.Clear();
```

In a Burst job, use a `SetCommandBuffer<T>` captured as a `[FromWorld]` job field (or passed as `in SetCommandBuffer<T>` on a `[WrapAsJob]` method):

```csharp
// In a Burst job (also accepts EntityIndex directly to skip handle lookup)
highlightedBuffer.Add(handle, world);
highlightedBuffer.Remove(handle, world);
highlightedBuffer.Clear();
```

!!! warning "Don't mutate a set while iterating it"
    An immediate `Add` / `Remove` / `Clear` on a group of the **same set you are currently iterating** via `InSet<T>()` throws `InvalidOperationException` (in C# and Burst) when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled. Without checks, iteration corrupts silently — entries get skipped, revisited, or read from stale memory.

    To mutate a set while iterating it, prefer the deferred APIs or stage changes in a `NativeList<EntityHandle>` and apply them after the loop.

## Querying by set

```csharp
// ForEachEntity
[ForEachEntity(Set = typeof(HighlightedParticle))]
void Execute(in ParticleView particle) { /* only visits set members */ }

// Aspect query
foreach (var particle in ParticleView.Query(World).InSet<HighlightedParticle>())
{
    particle.Color = Color.yellow;
}

// Count
int highlighted = World.Query().InSet<HighlightedParticle>().Count();
```

## Per-frame staging

A common pattern is using a set as a **per-step scratch list** in the `Fixed` phase. One system clears and populates it; downstream systems iterate only the members instead of recomputing the same predicate.

To make this work *within a single step*, use the **immediate** APIs. Deferred set operations only land at the next submission, so a downstream system in the same step would see the previous step's contents.

```csharp
public partial class TargetScanSystem : ISystem
{
    public void Execute()
    {
        // Cache the writer once — Set<T>().Write does a sync up front.
        var inRange = World.Set<InRangeTargets>().Write;

        inRange.Clear();

        foreach (var unit in UnitView.Query(World).WithTags<GameTags.Enemy>())
        {
            if (IsInRange(unit.Position))
                inRange.Add(unit.Handle(World));
        }
    }

    partial struct UnitView : IAspect, IRead<Position> { }
}

[ExecuteAfter(typeof(TargetScanSystem))]
public partial class AttackSystem : ISystem
{
    [ForEachEntity(Set = typeof(InRangeTargets))]
    void Execute(ref Health health) { /* ... */ }
}
```

Notes:

- Cache the `SetWrite<T>` returned by `Set<T>().Write` outside the loop. Each `.Write` access syncs outstanding job writes; caching syncs once, then writes hit the buffer directly.
- From a Burst job, capture a `SetCommandBuffer<T>` as a field for thread-safe `Add` / `Remove` / `Clear`. Job-side `Clear` wipes pre-existing contents and supersedes any `Add` / `Remove` queued during the same job execution — analogous to `Set<T>().DeferredClear()`.

## Sets vs Partitions

| | Partitions | Sets |
|---|---|---|
| **Cost of change** | Copies entity's components to another group's buffers | Lightweight add/remove in sparse index |
| **Iteration** | All entities with that tag are contiguous in memory | Sparse — only set members are visited |
| **Best for** | Core identity, maximum cache locality | Dynamic membership, temporary flags, filtering |

Both [partitions](../core/templates.md#partitions) and sets can represent state. Tag changes move entity data in memory, giving dense iteration. Set changes are cheap but iteration is sparse. See [Entity Subset Patterns](../guides/entity-subset-patterns.md) for a deeper comparison.

## See also

- [Sample 08 — Sets](../samples/08-sets.md): a complete example of producer/consumer set membership across systems.
