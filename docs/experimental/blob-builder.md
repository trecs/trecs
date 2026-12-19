# BlobBuilder

!!! warning "Experimental"
    `BlobBuilder`, `BlobArray<T>`, `BlobPtr<T>`, and the `NativeBlobRef.AllocTakingOwnership` flow are experimental and may change in future 0.x releases.

`BlobBuilder` constructs a *relocatable blob*: a single contiguous native allocation whose internal references are stored as **offsets relative to each offset field's own address**, rather than relative to the root or as absolute pointers. That design provides three properties automatically:

1. **Memcpy-relocatable.** Copy the allocation to another address and every internal reference remains valid, because each offset moves with the rest of the blob.
2. **Type-honest.** `BlobArray<T>` (8 bytes: offset + length) and `BlobPtr<T>` (4 bytes: offset) accurately represent their in-struct size; `sizeof(T)` never understates the root struct.
3. **No `unsafe` at typical call sites.** Building a blob with indexers happens inside a plain managed `using` block; only optional bulk fills through `GetUnsafePtr()` require `unsafe`.

The finalized allocation can be handed to `NativeBlobRef.AllocTakingOwnership` (World or `BlobCache` scope) or `NativeHeapPtr.AllocTakingOwnership` (single-owner mutable native allocation). See [Shared Heap Data](shared-heap-data.md) for the surrounding seeder and `BlobId` patterns.

## When to use `BlobBuilder`

Use `BlobBuilder` when a native blob contains variable-length data that does not fit inline fixed collections (`FixedArray256<T>` is the largest inline array):

- The payload size depends on runtime or authored inputs (heightmap resolution, navmesh polygon count, baked AI behavior tables).
- The payload exceeds 256 elements.
- You want a single allocation and single lifecycle rather than a `NativeBlobRef<T>` paired with a separate `TrecsArray<T>`.

If your blob fits inside a fixed-size struct, prefer the simpler `NativeBlobRef.Alloc(world, blobId, in value)` path.

## Core types

- **`BlobArray<T>`** — 8-byte readonly struct storing a self-relative offset and length. Lives inside a blob root; exposes a `ref readonly T` indexer, `Length`, `foreach` iteration, and `GetUnsafePtr()`.
- **`BlobPtr<T>`** — 4-byte readonly struct storing a self-relative offset to a single `T`. Matches Unity DOTS `BlobPtr<T>` and exposes `IsValid`, `ref readonly T Value`, and `GetUnsafePtr()`.
- **`BlobBuilder`** — disposable `ref struct` backed by chunked temporary memory (optional `chunkSize`, default 64 KB). Reserves space for the root and nested fields, tracks offset patches, and finalizes everything into one `Allocator.Persistent` allocation at `Build`.
- **`BlobBuilderArray<T>`** — writable view returned by `Allocate(in field, length)` with a `ref T` indexer, valid until the builder is disposed.

## Complete example

A level blob containing a fixed header, an optional spawn point via `BlobPtr<T>`, and a variable-length array via `BlobArray<T>`:

```csharp
public struct LevelBlob
{
    public int Seed;
    public BlobPtr<float3> SpawnPoint;
    public BlobArray<float> Heights;
}
```

Declaring the root as a plain `struct` with no instance methods satisfies `TRECS124` (there are no non-readonly methods that could cause defensive copies) and lets the seeder assign fields directly. Post-seed mutation is still blocked because `NativeBlobRef<T>.Read` returns `ref readonly T`. (A `readonly struct` with constructor assignment also works.)

Build and seed:

```csharp
NativeBlobRef<LevelBlob> anchor;
using (var builder = new BlobBuilder(Allocator.Temp))
{
    ref var root = ref builder.ConstructRoot<LevelBlob>();
    root.Seed = 42;

    ref var spawn = ref builder.Allocate(in root.SpawnPoint);
    spawn = new float3(1, 2, 3);

    var heights = builder.Allocate(in root.Heights, 3);
    heights[0] = 0.5f;
    heights[1] = 1.5f;
    heights[2] = 2.5f;

    anchor = builder.Build<LevelBlob>(world, blobId);
}
```

Read from the main thread or a Burst job:

```csharp
ref readonly var level = ref anchor.Read(world).Value;
int seed = level.Seed;
if (level.SpawnPoint.IsValid)
{
    float3 spawn = level.SpawnPoint.Value;
}
float h = level.Heights[1];
```

Store the handle on a component like any other `NativeBlobRef<T>`:

```csharp
[Unwrap]
public partial struct LevelRef : IEntityComponent
{
    public NativeBlobRef<LevelBlob> Value;
}
```

`BlobArray<T>` and `BlobPtr<T>` cannot live directly on an ECS component — their relative offsets are only meaningful inside the enclosing blob allocation.

## Construction order

Inside the `using` block:

1. Call **`ConstructRoot<T>()`** once to reserve the root struct and get a writable `ref T`.
2. Initialize the root's scalar fields.
3. Call **`Allocate(in root.SomeArray, length)`** for each `BlobArray<T>` field and **`Allocate(in root.SomePtr)`** for each populated `BlobPtr<T>` field.
4. Fill the allocated elements through the returned `BlobBuilderArray<T>` or `ref T` (or `GetUnsafePtr()` for bulk copies).
5. Call **`Build<T>(world, blobId)`** (or `BuildNativeBlobAllocation()` for custom ownership hand-off) before the `using` block disposes the temporary chunks.

Because the builder uses chunked storage, pointers returned by earlier `Allocate` calls remain valid across later `Allocate` calls, so you can interleave allocations and fills freely.

## Alignment

`Allocate` defaults to `UnsafeUtility.AlignOf<T>()`. Pass an explicit alignment (up to 16 bytes) when an element type wraps SIMD values such as `float4` (whose `AlignOf` reports 4) or requires specific bus alignment.

## Lifecycle and ownership

`BlobBuilder` and its output have independent lifecycles:

- The builder's working chunks use the allocator passed to `new BlobBuilder(allocator)` (typically `Allocator.Temp`) and are freed on `Dispose()`.
- `Build<T>(world, blobId)` allocates a single `Allocator.Persistent` buffer, copies and patches all chunks into it, and hands ownership to `NativeBlobRef.AllocTakingOwnership` (automatically freeing the buffer if hand-off throws). Once `Build<T>` returns, the heap owns the buffer and frees it when the last handle is disposed.
- If you use the lower-level `BuildNativeBlobAllocation()`, you own the returned `NativeBlobAllocation` until you pass it to `NativeBlobRef.AllocTakingOwnership` (World or `BlobCache` scope) or `NativeHeapPtr.AllocTakingOwnership`.

## Relocatability in practice

Because every internal offset is self-relative, copying the raw bytes of a `NativeBlobAllocation` to a new address (or writing them to disk and reading them back) produces a valid blob with no pointer fixup:

```csharp
NativeBlobAllocation original;
using (var builder = new BlobBuilder(Allocator.Temp))
{
    ref var root = ref builder.ConstructRoot<LevelBlob>();
    var heights = builder.Allocate(in root.Heights, 3);
    heights[0] = 0.5f;
    original = builder.BuildNativeBlobAllocation();
}

byte* copy = (byte*)AllocatorManager.Allocate(
    Allocator.Persistent, original.AllocSize, original.Alignment, items: 1);
UnsafeUtility.MemCpy(copy, (void*)original.Ptr, original.AllocSize);

ref readonly var moved = ref UnsafeUtility.AsRef<LevelBlob>(copy);
float h0 = moved.Heights[0]; // resolves relative to its new address

AllocatorManager.Free(Allocator.Persistent, copy, original.AllocSize, original.Alignment, items: 1);
AllocatorManager.Free(Allocator.Persistent, (void*)original.Ptr, original.AllocSize, original.Alignment, items: 1);
```

## Comparison with other approaches

| Pattern | When to use | Notes |
|---------|-------------|-------|
| `NativeBlobRef.Alloc(world, id, in value)` | Fixed-size struct (optionally containing `FixedArray256<T>`). | Simplest; copies the struct into the heap. Capped by inline storage. |
| `BlobBuilder` + `NativeBlobRef.AllocTakingOwnership` | Shared unmanaged data with variable-length arrays or optional sub-structs. | Single relocatable allocation; no inline size cap. |
| `TrecsArray<T>` on a component | Per-entity variable-length array (not shared across entities). | See [Dynamic Collections](dynamic-collections.md). |

## `BlobPtr<T>` — single-element relative pointer

`BlobPtr<T>` is the 4-byte single-element counterpart to `BlobArray<T>`. Leave a `BlobPtr<T>` field at `default` to represent an absent optional sub-struct (`IsValid == false`), or populate it with `builder.Allocate(in field)`. Like `BlobArray<T>`, `BlobPtr<T>` is marked `[NonCopyable]` because copying it onto the stack invalidates its self-relative offset.

## Nested `BlobArray<T>`

A `BlobArray<T>` inside an element of another `BlobArray<T>` works with the same `Allocate` call, because the outer `BlobBuilderArray<T>` indexer returns `ref TElement` inside builder-owned chunk memory:

```csharp
public struct Polygon { public int Id; public BlobArray<int> Vertices; }
public struct Region  { public int RegionId; public BlobArray<Polygon> Polygons; }
public struct NavMesh { public BlobArray<Region> Regions; }

using (var builder = new BlobBuilder(Allocator.Temp))
{
    ref var nav = ref builder.ConstructRoot<NavMesh>();

    var regions = builder.Allocate(in nav.Regions, regionCount);
    for (int i = 0; i < regionCount; i++)
    {
        regions[i] = new Region { RegionId = i, Polygons = default };

        var polys = builder.Allocate(in regions[i].Polygons, polyCount[i]);
        for (int j = 0; j < polyCount[i]; j++)
        {
            polys[j] = new Polygon { Id = j, Vertices = default };
            var verts = builder.Allocate(in polys[j].Vertices, vertexCount[i][j]);
            // fill verts...
        }
    }

    var navRef = builder.Build<NavMesh>(world, navMeshId);
}
```

The `[NonCopyable]` rule propagates transitively through fields, so `Polygon`, `Region`, and `NavMesh` are automatically treated as non-copyable by `TRECS118`/`TRECS119` without needing explicit `[NonCopyable]` attributes.

## Current limitations

- **`BlobString`** (UTF-8 inline strings) is not implemented yet.
