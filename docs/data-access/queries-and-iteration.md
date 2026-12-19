# Queries & Iteration

Find and iterate over entities by tag, component, or [set](../entity-management/sets.md) membership.

Two entry points:

- **`[ForEachEntity]`** — a method that becomes the body of an auto-generated loop. See [Systems — ForEachEntity](../core/systems.md#foreachentity).
- **`World.Query()`** — a fluent builder for manual `foreach` loops.

## ForEachEntity

```csharp
// By tag
[ForEachEntity(typeof(GameTags.Player))]
void Execute(ref Position position, in Velocity velocity) { ... }

// By multiple tags
[ForEachEntity(typeof(BallTags.Ball), typeof(BallTags.Active))]
void Execute(in ActiveBall ball) { ... }

// By components (any template that declares these components, regardless of tags)
[ForEachEntity(MatchByComponents = true)]
void Execute(ref Position position, in Velocity velocity) { ... }

// By set membership
[ForEachEntity(typeof(GameTags.Particle), Set = typeof(SampleSets.Highlighted))]
void Execute(in ParticleView particle) { ... }
```

The named `Tag = typeof(...)` / `Tags = new[] { typeof(...) }` properties also work. The positional form above is the canonical style.

## QueryBuilder

`WorldAccessor.Query()` returns a fluent `QueryBuilder`. Chain filters, then call a terminator.

### Filters

```csharp
// Tags
World.Query().WithTags<GameTags.Player>()
World.Query().WithTags<GameTags.Player, GameTags.Active>()
World.Query().WithoutTags<GameTags.Dead>()

// Components
World.Query().WithComponents<Position, Velocity>()
World.Query().WithoutComponents<Frozen>()
```

`WithTags` / `WithoutTags` and `WithComponents` / `WithoutComponents` accept 1–4 generic type arguments (or a `TagSet` / `ComponentTypeIdSet` for larger or runtime sets). Component queries read cached static sets and cost the same as tag queries. Combine filters when a tag is shared across templates with different component layouts (up to 15 filter terms per query):

```csharp
// Renderable entities that also have a Velocity component (skips static obstacles).
foreach (EntityHandle entity in World.Query()
    .WithTags<CommonTags.Renderable>()
    .WithComponents<Velocity>()
    .Handles())
{
    // ...
}
```

A query must have at least one filter — terminators throw `InvalidOperationException` otherwise when safety checks are enabled. `QueryBuilder` and `SparseQueryBuilder` (`InSet`) work in Burst on the main thread as well as in C#.

### Terminators

```csharp
// Iterate entity handles — primary path
foreach (EntityHandle entity in World.Query().WithTags<GameTags.Player>().Handles())
{
    ref Position pos = ref entity.Component<Position>(World).Write;
    pos.Value.y += 1f;
}

// Count
int total = World.Query().WithTags<GameTags.Enemy>().Count();

// Single entity (asserts exactly one match) — returns an EntityHandle
EntityHandle player = World.Query().WithTags<GameTags.Player>().SingleHandle();
ref Health hp = ref player.Component<Health>(World).Write;

// Single, no-throw form
if (World.Query().WithTags<GameTags.Player>().TrySingleHandle(out var p))
{
    ref readonly Position pos = ref p.Component<Position>(World).Read;
}
```

Other terminators and helpers: `Indices()` / `SingleIndex()` / `TrySingleIndex(out var idx)` for transient [`EntityIndex`](../advanced/entity-index.md) iteration, `Groups()` and `Matches(GroupIndex)` for Burst-compatible group inspection, and `WorldAccessor` counters `CountAllEntities()`, `CountEntitiesWithTags<T>()`, and `CountEntitiesInGroup(GroupIndex)`.

### Sets

`InSet<T>()` filters to members of the given [set](../entity-management/sets.md). Only one set filter per query — test additional sets inside the loop body.

```csharp
foreach (var entity in World.Query()
    .WithTags<GameTags.Particle>()
    .InSet<HighlightedParticles>()
    .Handles())
{
    // ...
}
```

## Aspect queries

Every [aspect](aspects.md) gets a generated `Query()` method that bundles component access into the iteration variable. Read and write through the aspect's properties instead of going through `entity.Component<T>(World)`:

```csharp
partial struct PlayerView : IAspect, IRead<Position>, IWrite<Health> { }

foreach (var player in PlayerView.Query(World).WithTags<GameTags.Player>())
{
    float3 pos = player.Position;
    player.Health -= 1f;
}
```

Aspect queries do **not** auto-filter by the aspect's declared components — always scope with `WithTags<…>()`, `WithoutTags<…>()`, `MatchByComponents()`, or `InSet<…>()`.

```csharp
// Match by the aspect's component shape, regardless of tags.
foreach (var boid in Boid.Query(World).MatchByComponents()) { ... }
```

`PlayerView.Query(World).WithTags<GameTags.Player>().Single()` works as well.

## GlobalIndex

Inside a `[WrapAsJob]` static method or a manual component-mode job struct, `[GlobalIndex] int` provides a packed index from `0` to `total − 1` spanning every matched group — useful for filling a contiguous output array across groups (`[GlobalIndex]` is not supported on main-thread `[ForEachEntity]` methods):

```csharp
[ForEachEntity(typeof(DocTags.Unit))]
[WrapAsJob]
static void CopyPositions(
    in Position pos,
    [GlobalIndex] int globalIndex,
    [PassThroughArgument] NativeArray<float3> outputs)
{
    outputs[globalIndex] = pos.Value;
}
```

## GroupSlices

For performance-critical loops needing direct buffer access, iterate per group via `GroupSlices()` rather than per entity. See [GroupSlices](../advanced/groups-and-tagsets.md#groupslices).

## Where queries are allowed

The accessor's [role](../advanced/accessor-roles.md) determines which groups a query can resolve — Fixed-role accessors cannot iterate `[VariableUpdateOnly]` groups, for example. The terminator throws `InvalidOperationException` (when safety checks are enabled) if a query matches groups the accessor is not permitted to read.

