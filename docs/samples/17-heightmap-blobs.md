# 17 — Heightmap Blobs

Derive a shared blob's `BlobId` from a content "recipe" — the exact inputs that produce the data — so independent call sites with the same inputs converge on one cached blob, and the expensive build only runs on a cache miss. Compare with [Sample 14 — Blob Seed Pattern](14-blob-seed-pattern.md), which uses hand-authored stable `BlobId`s instead.

**Source:** `com.trecs.core/Samples~/Tutorials/17_HeightmapBlobs/`

## What it does

A green wireframe-style surface plus a row of orange spheres. Each character wanders smoothly across the XZ plane via 2D Perlin noise; a per-flavor heightmap-follower system reads the shared heightmap blob and writes the resulting Y back to `Position`. The result: characters slide over the bumps of the surface they're walking on.

The same noise function drives both the visual mesh and the runtime sampling, so the visual matches what the characters feel.

## Four flavors, one sample

The `Flavor` field on `SampleSettings` (or `FlavorOverride` from tests) selects which path to demonstrate:

- **`ManagedBlobRef`** — `HeightmapData` is a managed class holding a `float[]`, living on the world's shared heap behind a 4-byte `BlobRef<HeightmapData>` component. The class is marked `[Immutable]` and structurally audited by `TRECS126` (class adoption path). `ManagedHeightmapFollower` runs on the main thread and dereferences via `heightmap.Value.Get(World)`.

- **`NativeBlobRefInline`** — `NativeHeightmapData` is an unmanaged struct with the height grid inline (`FixedArray256<float>`), behind a 4-byte `NativeBlobRef<NativeHeightmapData>` component. `NativeHeightmapFollower` is a `[RunInBurst]` `[WrapAsJob]` Burst job that resolves the pointer via `ConcurrentWorld` and reads the heights inline. Simplest seed path: `NativeBlobRef.Alloc(world, blobId, in value)` copies the built blob into the heap slot. Capped at 256 cells by the inline storage.

- **`NativeBlobRefTakingOwnership`** — `NativeHeightmapDataLarge` is a small header struct (descriptor) with a `BlobArray<float> Heights` field whose data lives in the same allocation via relative offsets. Seeded via [`BlobBuilder`](../experimental/blob-builder.md) + `NativeBlobRef.AllocTakingOwnership`: the builder reserves space for the root and heights together, fills the heights into its working buffer, then copies the buffer into a single persistent heap allocation that the heap takes ownership of. Saves the stack-to-field copy the inline flavor pays, and has no inline cap; same Burst-job read path as the inline variant.

- **`ManagedBlobRefInterface`** — `MutableHeightmapData` is a mutable managed class (public fields, populated via an object initializer rather than a constructor), exposed to entity-side callers through the `[Immutable]` `IReadOnlyHeightmapData` interface. The `BlobRef<IReadOnlyHeightmapData>` handle is the same 4-byte shape as `ManagedBlobRef`; only the type parameter differs. `InterfaceHeightmapFollower` reads through the interface on the main thread — the underlying concrete type's mutable surface is unreachable from there without an explicit downcast. See [Shared Heap Data](../experimental/shared-heap-data.md) for when to pick the class route vs the interface route.

In all four flavors, every character entity holds its own 4-byte handle, and all handles point at the same underlying blob — the heightmap data lives once on the heap regardless of character count.

### Choosing a native flavor

| | `NativeBlobRefInline` | `NativeBlobRefTakingOwnership` |
|---|---|---|
| **Size cap** | ≤ 256 cells (`FixedArray256<float>`) | unbounded |
| **Seed copies** | one stack-to-field copy into the local blob, then one copy into the heap | one copy from builder chunks into the heap (the stack-to-field hop is gone) |
| **Seed-site code** | `BuildNativeHeightsInline(...)` + `NativeBlobRef.Alloc(world, blobId, in blob)` | `using (var builder = new BlobBuilder(...))` → `Allocate(in root.Heights, cells)` → `Build<T>(world, blobId)` |
| **Read site** | identical (Burst job over `NativeBlobRef<T>`) | identical (Burst job over `NativeBlobRef<T>`) |

Pick `NativeBlobRefInline` when the blob comfortably fits in `FixedArray256<T>` and simpler seed code wins. Pick `NativeBlobRefTakingOwnership` when the blob exceeds that cap, or when the one-time seed-side copy is genuinely on a hot path (rare — the seed runs once per unique descriptor, since the `BlobId` cache absorbs repeat builds).

## Why behind a pointer instead of inline?

`NativeHeightmapData` is fully self-contained — descriptor plus `FixedArray256<float>` — and only about 1 KB. You could put it directly on each character's component and skip the pointer entirely. So why the indirection?

1. **Deduplication.** Each character holds a 4-byte handle, not its own copy of the heightmap. Inline would mean *N* characters × 1 KB of duplicated bytes that the chunk iterator strides over on every frame, even though every copy is identical.
2. **Chunk-row size.** ECS iteration cost scales with the row size of each archetype. A 4-byte handle keeps the character archetype lean; a 1 KB inline blob would make every system iterating these characters touch 1 KB per entity, even systems that never read the heightmap.
3. **Snapshot cost** — the next section.

If the blob were per-entity rather than shared (a different heightmap per character), reasons (1) and (3) would still favor `NativeBlobRef` with a content-derived `BlobId`; reason (2) less so.

## Snapshot cost — why this scales

For rollback netcode, replay recording, or any system that snapshots state, the per-entity snapshot captures the `BlobId` — not the blob's contents. The blob bytes live on the world's heap, outside the per-frame snapshot path, because `NativeBlobRef<T>` is immutable: there's nothing to capture frame-to-frame.

Snapshot cost per pointer is **constant regardless of payload size**. A 1 MB heightmap referenced by 1000 entities costs 1000 `BlobId`s in each snapshot — not 1000 × 1 MB. Inline storage of the same blob would scale rollback memory with `payload_size × entity_count × ring_buffer_depth`, which gets prohibitive once payloads grow.

On restore, the heap must already contain a blob under the captured `BlobId`. The seeder pattern handles this: a long-lived holder (here, `SceneInitializer`) keeps the blob alive across the rollback window so entity-side handles always resolve. See [Shared Heap Data](../experimental/shared-heap-data.md#the-seeder).

## The content-recipe pattern

The key idea is how the `BlobId` is derived. Define a struct capturing every input that determines the blob's content:

```csharp
public readonly partial struct HeightmapDescriptor
{
    public int Resolution { get; init; }
    public float WorldSize { get; init; }
    public float MaxHeight { get; init; }
    public uint Seed { get; init; }
    public float Frequency { get; init; }
}
```

Register a `BlitSerializer<HeightmapDescriptor>` so `UniqueHashGenerator` can serialize the descriptor to bytes:

```csharp
var worldBuilder = new WorldBuilder()
    .RegisterSerializer(new BlitSerializer<HeightmapDescriptor>());
```

At init time, hash the descriptor into a `BlobId`, then probe the cache before doing the expensive build:

```csharp
var blobId = new BlobId(_hashGenerator.Generate(descriptor));

_managedAnchor = BlobRef.GetOrAlloc(
    world,
    blobId,
    () => new HeightmapData(
        descriptor,
        HeightmapBuilder.BuildManagedHeights(descriptor)));
```

`BlobRef.GetOrAlloc` runs the factory only when the cache misses — the same recipe produces the same hash, the same `BlobId`, and the same cached blob.

The inline native flavor follows the same shape with `NativeBlobRef.TryGet` then `NativeBlobRef.Alloc`:

```csharp
if (!NativeBlobRef.TryGet(world, blobId, out _nativeAnchor))
{
    var blob = HeightmapBuilder.BuildNativeHeightsInline(descriptor);
    _nativeAnchor = NativeBlobRef.Alloc(world, blobId, in blob);
}
```

The taking-ownership flavor uses [`BlobBuilder`](../experimental/blob-builder.md) to lay out the root struct and heights as a single contiguous allocation, with `Heights`'s `BlobArray<float>` offset patched at finalize time:

```csharp
if (!NativeBlobRef.TryGet(world, blobId, out _nativeLargeAnchor))
{
    var cells = descriptor.Resolution * descriptor.Resolution;
    using (var builder = new BlobBuilder(Allocator.Temp))
    {
        ref var root = ref builder.ConstructRoot<NativeHeightmapDataLarge>();
        root.Descriptor = descriptor;

        var heights = builder.Allocate(in root.Heights, cells);
        // Fill the heights directly into the builder's reserved region
        for (int z = 0; z < descriptor.Resolution; z++)
            for (int x = 0; x < descriptor.Resolution; x++)
                heights[z * descriptor.Resolution + x] =
                    HeightmapBuilder.SampleNoise(x, z, descriptor);

        _nativeLargeAnchor = builder.Build<NativeHeightmapDataLarge>(world, blobId);
    }
}
```

`BlobBuilder.Build` allocates a fresh `Allocator.Persistent` buffer, copies the working chunks into it with the `Heights` offset resolved, and hands it to `NativeBlobRef.AllocTakingOwnership`. The heap frees the buffer through `AllocatorManager.Free` when the refcount hits zero. See [BlobBuilder](../experimental/blob-builder.md) for how the relative-offset layout makes the blob relocatable.

## Sampling in a Burst job

The native flavor's sampling system is a `[RunInBurst]` `[WrapAsJob]` static method that resolves the pointer through `ConcurrentWorld`:

```csharp
[RunInBurst]
public partial class NativeHeightmapFollower : ISystem
{
    [ForEachEntity(typeof(SampleTags.Character), typeof(SampleTags.NativeFollower))]
    [WrapAsJob]
    static void Execute(
        in NativeHeightmapRef heightmap,
        ref Position position,
        in ConcurrentWorld world)
    {
        ref readonly var data = ref heightmap.Value.Read(world).Value;
        // ... bilinear sample via data.Get(...), write to position.Value.y
    }
}
```

The source generator wraps the static method into a Burst-compiled job struct. Per-blob `AtomicSafetyHandle`s on `NativeSharedRead<T>` are read-only, so many jobs can read the same shared blob in parallel without contention.

## When to use content-derived blobs

- The blob is expensive to build and is a pure function of a small set of inputs — cave geometry, navmesh, level layouts, baked AI behavior, mesh colliders, etc.
- You want different runs to share the cached result automatically when the inputs match, without having to choose a stable ID by hand.
- The same blob may be requested by many independent subsystems and you want them to converge on one slot in the cache without coordination.
- You snapshot or roll back game state and don't want large immutable blobs duplicated into the rollback ring buffer.

When asset identities are known statically (such as named palettes), use hand-authored `BlobId` constants — [Sample 14](14-blob-seed-pattern.md). For per-entity mutable data, use `ObjectRef<T>` or `NativeHeapPtr<T>` — [Sample 10 — Dynamic Collections](10-dynamic-collections.md).

## Cleanup discipline

Same as Sample 14: `SceneInitializer` holds the seeder anchor (`BlobRef` / `NativeBlobRef`) as a member and disposes it explicitly in `Dispose()`. It also registers an `OnRemoved` observer for the active flavor to dispose each character's handle when that entity is removed, matching the pattern in [Sample 10](10-dynamic-collections.md) and [Sample 14](14-blob-seed-pattern.md).

## Concepts introduced

- **Content-derived `BlobId`** — hash the inputs that determine the blob's content via `UniqueHashGenerator.Generate(descriptor)` and feed the result into `new BlobId(hash)`
- **`BlobRef.GetOrAlloc(world, id, factory)`** — cache-miss-only factory invocation; the same recipe skips rebuilding the blob
- **`NativeBlobRef` + `[RunInBurst]` + `[WrapAsJob]`** — Burst-job sampling of an unmanaged shared blob via `ConcurrentWorld`
- **`BlobBuilder` + `BlobArray<T>`** — relocatable single-allocation blob layout via relative offsets; seed-site `using` block with no `unsafe` code. See [BlobBuilder](../experimental/blob-builder.md).
- **`BlitSerializer<T>` + `UniqueHashGenerator`** — the bytes-to-hash pipeline for any blittable typed input
- **Off-snapshot storage** — immutable shared blobs sit outside the per-frame snapshot path; only the `BlobId` round-trips on snapshot and rollback
