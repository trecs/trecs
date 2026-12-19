# Tags

Tags are zero-cost marker structs that carry no data and classify entities for templates, systems, and queries.

## Defining tags

Tags are empty structs implementing `ITag`:

```csharp
public static class GameTags
{
    public struct Player : ITag { }
    public struct Enemy : ITag { }
    public struct Bullet : ITag { }
}
```

## Tags on templates

Tags are declared via `ITagged`:

```csharp
public partial class SpinnerEntity : ITemplate, ITagged<SampleTags.Spinner>
{
    Rotation Rotation;
}
```

See [Templates](templates.md).

## Tags in systems

Systems target tag combinations to iterate only matching entities:

```csharp
[ForEachEntity(typeof(SampleTags.Spinner))]
void Execute(ref Rotation rotation) { /* ... */ }

[ForEachEntity(typeof(BallTags.Ball), typeof(BallTags.Active))]
void Execute(in ActiveBall ball) { /* ... */ }
```

Tags also drive manual iteration. `World.Query()` and aspect queries both accept tag filters:

```csharp
// Aspect query — bundled component access through the aspect's properties.
foreach (var player in PlayerView.Query(World).WithTags<GameTags.Player>())
{
    player.Position += player.Velocity * World.DeltaTime;
}

// World.Query().SingleHandle() — returns an EntityHandle; useful when no aspect fits.
EntityHandle boss = World.Query().WithTags<GameTags.Boss>().SingleHandle();
```

See [Queries & Iteration](../data-access/queries-and-iteration.md) for exclusion filters (`Without` / `WithoutTags`), `TagSet` (for more than four tags or runtime combinations), and query terminators. For dynamic partition tags added or removed at runtime (`SetTag<T>` / `UnsetTag<T>`), see [Templates — Partitions](templates.md#partitions).

## Storage

Entities with the same tag combination are stored together in contiguous component buffers for cache-friendly iteration. Use `World.GroupHasTag<T>(group)` to inspect a group's tags at runtime (including in Burst).

For the storage model and the low-level `TagSet` / `GroupIndex` / `Tag<T>` APIs, see [Groups, GroupIndex & TagSets](../advanced/groups-and-tagsets.md).
