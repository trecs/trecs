# 14 — Blob Seed Pattern

Store large immutable assets on the shared heap under caller-authored `BlobId`s so many entities can reference the same data by a content-pipeline-stable ID.

**Source:** `com.trecs.core/Samples~/Tutorials/14_BlobSeedPattern/`

## What it does

A 6×6 grid of cubes cycles through one of two color palettes. Each palette is an `[Immutable] sealed class ColorPalette` holding a `Color[]` exposed as `IReadOnlyList<Color>` — managed data that can't live in an unmanaged component — stored once on the shared heap. Each cube holds a 4-byte `BlobRef<ColorPalette>` pointing at its palette. The two palettes are seeded under **stable, hand-authored `BlobId`s**, so the same identifier always refers to the same blob regardless of init-time call order.

## Why stable BlobIds?

Every `BlobRef.Alloc` and `NativeBlobRef.Alloc` requires a caller-supplied `BlobId`. Shared blobs are addressed by stable identifier so independent call sites resolve to the same allocation, and so the same identity survives snapshots, recordings, and reload. Hand-author the IDs as named constants:

```csharp
public static class PaletteIds
{
    public static readonly BlobId Warm = new(1001);
    public static readonly BlobId Cool = new(1002);
}
```

For content-derived `BlobId`s hashed from a recipe struct, see [Sample 17 — Heightmap Blobs](17-heightmap-blobs.md). This sample demonstrates hand-authored constants for static content assets.

## The seeder pattern

A long-lived seeder allocates each blob once at startup under its stable ID and **holds the resulting `BlobRef<T>` as a member field**. Without that anchor, the cache could evict the blob between init and the first entity spawn.

```csharp
public class PaletteSeeder
{
    readonly BlobCache _blobCache;
    BlobRef<ColorPalette> _warm;
    BlobRef<ColorPalette> _cool;

    public PaletteSeeder(BlobCache blobCache) => _blobCache = blobCache;

    public void Initialize()
    {
        // BlobRef.Alloc(cache, stableId, blob) seeds the blob under a caller-chosen
        // BlobId and returns a pinning handle. Later BlobRef.Acquire(world, stableId)
        // calls find the seeded blob and hand out ECS-refcounted handles to it.
        _warm = BlobRef.Alloc(_blobCache, PaletteIds.Warm, BuildWarm());
        _cool = BlobRef.Alloc(_blobCache, PaletteIds.Cool, BuildCool());
    }

    public void Dispose()
    {
        _warm.Dispose(_blobCache);
        _cool.Dispose(_blobCache);
    }
}
```

## Entity-side lookup

Entity spawners call `BlobRef.Acquire<T>(world, stableId)` — the **lookup-only** path. It finds the existing blob by ID, bumps its refcount, and returns a fresh handle:

```csharp
world
    .AddEntity<SampleTags.Swatch>()
    .Set(new Position(pos))
    .Set(new PaletteRef
    {
        Value = BlobRef.Acquire<ColorPalette>(world, paletteId),
        CycleSpeed = 0.3f,
    });
```

The component is plain and unmanaged — `BlobRef<T>` is a 4-byte value type:

```csharp
public partial struct PaletteRef : IEntityComponent
{
    public BlobRef<ColorPalette> Value;
    public float CycleSpeed;
}
```

## Reading the blob from a system

Systems dereference the handle through `WorldAccessor`, like any `BlobRef<T>`:

```csharp
public partial class PaletteCycleSystem : ISystem
{
    [ForEachEntity(typeof(SampleTags.Swatch))]
    void Execute(in PaletteRef palette, ref ColorComponent color)
    {
        var table = palette.Value.Get(World);
        // ... sample palette over time, write to ColorComponent
    }
}
```

Because the blob lives once in the shared heap, all 36 entities pointing at the same palette read the same immutable `ColorPalette` instance with no per-entity duplication. (Shared managed types must be marked `[Immutable]` — `TRECS125` and `TRECS126` reject mutable classes so snapshots and recordings stay deterministic.)

## Cleanup discipline

Pointers on components must be disposed when the entity is removed — the framework does **not** auto-dispose, because it can't know whether you copied the handle elsewhere. This sample registers an `OnRemoved` observer to dispose each entity's `BlobRef<ColorPalette>` handle when the entity is removed:

```csharp
world
    .Events.EntitiesWithTags<SampleTags.Swatch>()
    .OnRemoved(OnSwatchRemoved)
    .AddTo(_subscriptions);

[ForEachEntity]
void OnSwatchRemoved(in PaletteRef palette)
{
    palette.Value.Dispose(_accessor);
}
```

See also [Pointers — cleanup is manual](../experimental/pointers.md#cleanup-is-manual-for-entity-owned-pointers), [Sample 10 — Dynamic Collections](10-dynamic-collections.md), and [Shared Heap Data](../experimental/shared-heap-data.md) for the sharing patterns this sample illustrates.

## When to use the blob seed pattern

- Large, immutable assets that many entities share (color palettes, lookup tables, mesh metadata, spline definitions, AI behavior trees).
- Content pipelines where the blob's identity must survive across runs, recordings, or snapshots.
- Data too big or too managed (arrays, lookup tables, strings) to copy into each entity's component.

For per-entity mutable managed data that isn't shared, use `ObjectRef<T>` instead ([Sample 10](10-dynamic-collections.md)).

## Concepts introduced

- **Stable `BlobId`** — caller-authored identifiers that keep the same identity across runs, independent of init-time ordering
- **Seeder pattern** — a long-lived object allocates shared blobs at startup via `BlobRef.Alloc(cache, id, value)` and anchors their lifetime
- **`BlobRef.Alloc(cache, id, value)` vs `BlobRef.Acquire(world, id)`** — seeding (creates the blob and returns a pinning handle) vs lookup (acquires an ECS-refcounted handle to an already-seeded blob)
- **Cleanup ownership** — pointers on components must be disposed explicitly; an `OnRemoved` observer is the canonical place
