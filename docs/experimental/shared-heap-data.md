# Shared Heap Data

!!! warning "Experimental"
    The `BlobRef<T>`, `NativeBlobRef<T>`, `BlobCache`, and `BlobId` APIs on this page are experimental and may change in future 0.x releases.

When many entities share the same read-only data — a color palette, a heightmap, a baked navmesh, or a lookup table — storing a copy on every entity wastes memory. Instead, allocate the data once on the **shared heap** and store a 4-byte `BlobRef<T>` (managed) or `NativeBlobRef<T>` (unmanaged, Burst-safe) handle on each entity. Reference counting frees the allocation when the last handle is disposed.

The lifecycle has four steps:

1. **Assign a stable `BlobId`** so independent code and snapshots resolve the same blob.
2. **Seed the blob** — allocate it once at startup and hold a pinning handle so the cache does not evict it.
3. **Acquire handles for entities** — each entity receives its own `BlobRef<T>` or `NativeBlobRef<T>`.
4. **Dispose handles** when entities are removed. When the reference count drops to zero, the blob is released.

For the underlying pointer mechanics (`Clone`, `Dispose`, and input-scoped shared blobs), see [Pointers](pointers.md).

## BlobId — naming shared data

Every shared allocation takes a caller-supplied `BlobId`, a stable 64-bit identifier. Snapshots serialize the `BlobId` rather than the blob's contents, so pointers resolve across save/load as long as the same IDs are seeded.

```csharp
public static class PaletteIds
{
    public static readonly BlobId Warm = new(1001);
    public static readonly BlobId Cool = new(1002);
}
```

See [Choosing `BlobId` values](#choosing-blobid-values) below for ID generation strategies.

## Seeding — allocating shared data { #the-seeder }

A *seeder* allocates each shared blob once at startup and retains an anchor handle so `BlobCache` does not evict the blob before entities reference it.

Both `BlobRef<T>` and `NativeBlobRef<T>` work in two seeding scopes:

- **`BlobCache` scope** — `BlobRef.Alloc(blobCache, id, value)` / `NativeBlobRef.Alloc(blobCache, id, in value)`. Independent of any `World`; ideal when a seeder simply pins assets for one or more worlds.
- **World scope** — `BlobRef.Alloc(world, id, value)` / `NativeBlobRef.Alloc(world, id, in value)`. Registers directly on the world's shared heap; useful when a provider also hands out `Clone(world)` handles ([Pattern A](#pattern-a-clone-from-a-provider)).

A `BlobCache`-scoped seeder (from [Sample 14 — Blob Seed Pattern](../samples/14-blob-seed-pattern.md)):

```csharp
public class PaletteSeeder
{
    readonly BlobCache _blobCache;
    BlobRef<ColorPalette> _warm;
    BlobRef<ColorPalette> _cool;

    public PaletteSeeder(BlobCache blobCache) => _blobCache = blobCache;

    public void Initialize()
    {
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

The World-scoped equivalent (used with [Pattern A](#pattern-a-clone-from-a-provider)):

```csharp
public class PaletteSeeder
{
    readonly World _world;
    BlobRef<ColorPalette> _warm;
    BlobRef<ColorPalette> _cool;

    public PaletteSeeder(World world) => _world = world;

    public void Initialize()
    {
        var world = _world.CreateAccessor(AccessorRole.Unrestricted);
        _warm = BlobRef.Alloc(world, PaletteIds.Warm, BuildWarm());
        _cool = BlobRef.Alloc(world, PaletteIds.Cool, BuildCool());
    }

    public void Dispose()
    {
        var world = _world.CreateAccessor(AccessorRole.Unrestricted);
        _warm.Dispose(world);
        _cool.Dispose(world);
    }
}
```

## Immutability requirements { #two-adoption-paths-for-immutable }

Because `BlobCache` is not snapshotted alongside game state, mutating a shared blob after allocation silently breaks determinism. Trecs enforces immutability at compile time for both managed and native shared blobs:

- **Native shared blobs (`NativeBlobRef<T>`, `TRECS124`):** `T` must be a `readonly struct`, or a plain `struct` with no non-readonly instance methods (such as a `BlobBuilder` root struct — reads always go through `ref readonly T`).
- **Managed shared blobs (`BlobRef<T>`, `TRECS125`):** `T` must carry `[Trecs.Immutable]` (the only implicitly exempt reference type is `string`).

You can place `[Trecs.Immutable]` on either a class or an interface:

- **Class route** (`[Immutable] public sealed class Foo`): `TRECS126` audits the class structurally — every instance field must be `readonly`, no public setters (`init`-only is allowed), every base class above `object` must also carry `[Immutable]`, and public/internal/protected fields and properties must use safe immutable types. Private fields are exempt so a class can wrap a private `T[]` and expose it as `IReadOnlyList<T>` or `ReadOnlySpan<T>`. Best for small leaf types built in one constructor.
- **Interface route** (`[Immutable] public interface IReadOnlyFoo`): Mark a read-only interface `[Immutable]` and parameterize `BlobRef<T>` on it. The concrete class stays mutable for object initializers, pooling, or in-place deserialization, while entity-side callers see only the read-only interface.

### Interface route — worked example

From [Sample 17 — Heightmap Blobs](../samples/17-heightmap-blobs.md):

```csharp
[Immutable]
public interface IReadOnlyHeightmapData
{
    HeightmapDescriptor Descriptor { get; }
    IReadOnlyList<float> Heights { get; }
}

public sealed class MutableHeightmapData : IReadOnlyHeightmapData
{
    public HeightmapDescriptor Descriptor;
    public float[] Heights;

    HeightmapDescriptor IReadOnlyHeightmapData.Descriptor => Descriptor;
    IReadOnlyList<float> IReadOnlyHeightmapData.Heights => Heights;
}
```

Store the interface handle on the component:

```csharp
[Unwrap]
public partial struct InterfaceHeightmapRef : IEntityComponent
{
    public BlobRef<IReadOnlyHeightmapData> Value;
}
```

The seeder allocates the mutable concrete instance as `BlobRef<IReadOnlyHeightmapData>`, and systems read only the immutable interface.

### Safe property and field types

Public members on an `[Immutable]` type must use types in the safe set (`TRECS126`):

- Primitives, `string`, and enums.
- `readonly struct`s, pure-data structs (such as `Unity.Mathematics` vectors, matrices, and `quaternion`), and other `[Immutable]` classes or interfaces (recursively).
- Immutable and read-only BCL views — `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableDictionary<K, V>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableSortedDictionary<K, V>`, `ImmutableQueue<T>`, `ImmutableStack<T>`, `FrozenSet<T>`, `FrozenDictionary<K, V>`, `ReadOnlyMemory<T>`, `ReadOnlySpan<T>`, `ReadOnlyCollection<T>`, `ReadOnlyDictionary<K, V>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IReadOnlyDictionary<K, V>`, `IReadOnlySet<T>`, `IEnumerable<T>`, and `IReadOnlyIterableDictionary<K, V>`.
- Unity native read-only views — `NativeArray<T>.ReadOnly`, `NativeHashMap<K, V>.ReadOnly`, `NativeHashSet<T>.ReadOnly`, `NativeParallelHashMap<K, V>.ReadOnly`, `NativeParallelMultiHashMap<K, V>.ReadOnly`.

Events, writable indexers, pointer fields, and writable Unity native containers are rejected. Method return types on `[Immutable]` interfaces outside the safe set produce warning `TRECS127`; apply `[Trecs.AllowMutableReturn]` when returning a fresh copy or intentional alias:

```csharp
[Trecs.Immutable]
public interface IReadOnlyWorldRegion
{
    int CellCount { get; }

    [Trecs.AllowMutableReturn]
    Dictionary<int, List<short>> GetCellLookup();
}
```

### Limits

Two cases `[Immutable]` cannot prevent:

- **Aliasing across construction.** If a caller keeps a reference to a mutable collection passed into the constructor, they can mutate the blob afterward. Copy inputs or accept immutable collections.
- **Downcasting.** Casting `(MutableHeightmapData)handle.Get(world)` recovers the mutable class. Make the concrete type `internal` if you want to block external downcasts.

## Pattern A — clone from a provider

For a small, fixed set of shared assets, expose the seeder's World-scoped handles through a typed provider:

```csharp
public class PaletteProvider
{
    BlobRef<ColorPalette> _warm;
    BlobRef<ColorPalette> _cool;

    public void Initialize(WorldAccessor world)
    {
        _warm = BlobRef.Alloc(world, PaletteIds.Warm, BuildWarm());
        _cool = BlobRef.Alloc(world, PaletteIds.Cool, BuildCool());
    }

    public BlobRef<ColorPalette> NewWarmHandle(WorldAccessor world) => _warm.Clone(world);
    public BlobRef<ColorPalette> NewCoolHandle(WorldAccessor world) => _cool.Clone(world);

    public void Dispose(WorldAccessor world)
    {
        _warm.Dispose(world);
        _cool.Dispose(world);
    }
}
```

Spawners call `palettes.NewWarmHandle(world)` without knowing any `BlobId` constants.

## Pattern B — look up by stable `BlobId`

Any code with the `BlobId` can acquire a handle without holding a reference to the seeder:

```csharp
// Seeder pins the blob in BlobCache
_warm = BlobRef.Alloc(blobCache, PaletteIds.Warm, BuildWarm());

// Spawner acquires by ID
world.AddEntity<SampleTags.Swatch>()
    .Set(new PaletteRef
    {
        Value = BlobRef.Acquire<ColorPalette>(world, PaletteIds.Warm),
    });

// Safe lookup — returns false if the blob is not seeded yet
if (BlobRef.TryGet<ColorPalette>(world, PaletteIds.Warm, out var palette))
{
    // use palette
}
```

`Acquire` locates the blob, increments its reference count, and returns a World-scoped handle. `TryGet` returns `false` instead of throwing if the blob is missing. Both methods exist on `NativeBlobRef` as well.

Pattern B is required for:

- **Content-pipeline assets**, where IDs are baked into level data or derived by hashing descriptors (see [Sample 17 — Heightmap Blobs](../samples/17-heightmap-blobs.md)).
- **Snapshot reload**, where the snapshot stores each `BlobId` and resolves it against the live `BlobCache` on load.

## Choosing `BlobId` values

`BlobId` wraps a 64-bit `long` (zero is `BlobId.Null`). Store IDs as named constants:

- **Random 64-bit literals** (`new(0x7f3a9b21d4e6c5a8)`): zero collision risk across modules.
- **Domain keys** (`BlobIdGenerator.FromKey(42)` or `new BlobId(42)`): wraps an existing non-zero `long` ID (prefab ID, level ID, table constant).
- **Content hashes** (`BlobIdGenerator.FromBytes(bytes)` or `new BlobId(hashGenerator.Generate(descriptor))` via `UniqueHashGenerator`): derives the ID from raw bytes or a serialized recipe struct so identical inputs hit the same cache entry.
- **Hand-assigned integers** (`new(1001)`): simplest in a small single-module project.
