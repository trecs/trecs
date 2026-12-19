# Pointers

!!! warning "Experimental"
    The pointer types on this page (`ObjectRef<T>`, `BlobRef<T>`, `NativeHeapPtr<T>`, `NativeBlobRef<T>`) and the surrounding heap allocation API are experimental. Shapes and names may change in future 0.x releases.

## What pointers are for

A Trecs component is an unmanaged struct, so it can hold numbers, `float3` values, and other fixed-size value data, but **not** a `class`, a managed array, a `string`, or a Unity object.

To attach heap data to an entity, allocate it on the **heap** — a separate store Trecs manages alongside component buffers. Allocation returns a 4-byte unmanaged handle struct (`PtrHandle` wrapper) that fits directly in a component and resolves back to the object on demand:

```csharp
var trail = ObjectRef.Alloc(World, new Queue<float3>());  // 1. allocate on the heap
enemy.Component<TrailQueue>(World).Write.Value = trail;   // 2. store the 4-byte handle in a component
Queue<float3> q = trail.Get(World);                       // 3. resolve when needed
trail.Dispose(World);                                     // 4. free manually when done
```

The rest of this page covers the four pointer types, their scopes, and their lifecycles. For cross-entity sharing and stable IDs, see [Shared Heap Data](shared-heap-data.md).

## The four pointer types

Two axes pick the type you need:

1. **Managed or unmanaged data?** A `class` (or interface) is *managed* and can only be resolved in C# on the main thread. An `unmanaged` struct is *native* and works in Burst and parallel jobs.
2. **Exclusive owner or shared?** Exclusive handles (`ObjectRef<T>`, `NativeHeapPtr<T>`) have one owner and are mutable. Shared handles (`BlobRef<T>`, `NativeBlobRef<T>`) are reference-counted, keyed by a `BlobId`, and immutable — ideal for read-only data reused across many entities (palettes, heightmaps, navmeshes).

| Type | Ownership | Mutability | Payload (`T`) | Burst-safe |
|------|-----------|------------|---------------|------------|
| `ObjectRef<T>` | Exclusive | Mutable | Managed (`class`) | No |
| `BlobRef<T>` | Reference-counted | Immutable (`[Immutable]`) | Managed (`class`) | No |
| `NativeHeapPtr<T>` | Exclusive | Mutable | Unmanaged (`struct`) | Yes |
| `NativeBlobRef<T>` | Reference-counted | Immutable (`readonly` / `TRECS124`) | Unmanaged (`struct`) | Yes |

Each handle encodes its **scope** in the top 2 bits of `PtrHandle`:

- **World scope** (persistent, snapshotted with the world, must be disposed manually).
- **Input scope** (frame-scoped for `[Input]` components, read-only, freed automatically when the input frame retires).
- **`BlobCache` scope** (on `BlobRef<T>` and `NativeBlobRef<T>` only — pins a shared blob outside any `World`).

### Allocating (World scope)

All heap `Alloc`, `Acquire`, `TryGet`, `GetOrAlloc`, `Clone`, and `Dispose` operations require a main-thread `WorldAccessor` (not `ConcurrentWorld`):

```csharp
// Managed payloads (C# main thread)
ObjectRef<Queue<float3>> queueRef = ObjectRef.Alloc(World, new Queue<float3>());
BlobRef<ColorPalette> paletteRef  = BlobRef.Alloc(World, PaletteIds.Warm, BuildWarm());

// Unmanaged payloads (Burst-safe)
NativeHeapPtr<int> counterPtr = NativeHeapPtr.Alloc(World, 1);
NativeHeapPtr<NativeData> defaultPtr = NativeHeapPtr.Alloc<NativeData>(World); // zero-initialized (default)
NativeBlobRef<NativeHeightmapData> mapRef = NativeBlobRef.Alloc(World, mapId, in heightmap);
```

`BlobRef<T>` and `NativeBlobRef<T>` require a caller-supplied `BlobId` so independent systems can resolve the same blob and snapshots can round-trip the reference. `ObjectRef<T>` and `NativeHeapPtr<T>` are single-owner and take no ID.

For shared blobs, `GetOrAlloc` allocates on the first call and returns a new handle to the existing blob on subsequent calls:

```csharp
BlobRef<ColorPalette> palette = BlobRef.GetOrAlloc(World, PaletteIds.Warm, BuildWarm);
NativeBlobRef<NativeHeightmapData> map = NativeBlobRef.GetOrAlloc(World, mapId, BuildHeightmap);
```

### Reading and writing

Managed handles use `Get`, `TryGet`, and `CanGet`. Native handles use `Read` and `Write` wrappers that integrate with Unity's job-safety checks and accept `in ConcurrentWorld` (which `WorldAccessor` converts to implicitly):

```csharp
// Managed — Get returns the object reference
Queue<float3> queue = queueRef.Get(World);
ColorPalette palette = paletteRef.Get(World);

if (paletteRef.TryGet(World, out ColorPalette maybe)) { /* ... */ }
bool alive = paletteRef.CanGet(World);

// Native — Read / Write return safety-checked wrappers exposing .Value
ref readonly int current = ref counterPtr.Read(World).Value;
ref int writable = ref counterPtr.Write(World).Value;
writable++;

// NativeBlobRef is immutable — read-only, no Write wrapper
ref readonly var heightmap = ref mapRef.Read(World).Value;
```

To replace the object stored behind an `ObjectRef<T>`, call `Set`. Because `Set` is a `this ref` extension method, the caller needs writable access to the owning component:

```csharp
ref var comp = ref entity.Component<TrailQueue>(World).Write;
comp.Value.Set(World, new Queue<float3>());
```

### Storing pointers in components

Pointer handles are 4-byte unmanaged structs, so they live directly in component fields:

```csharp
[Immutable]
public sealed class ColorPalette
{
    readonly Color[] _colors;
    public ColorPalette(Color[] colors) => _colors = colors;
    public IReadOnlyList<Color> Colors => _colors;
}

public partial struct PaletteRef : IEntityComponent
{
    public BlobRef<ColorPalette> Value;
}

// At entity creation
World.AddEntity<SampleTags.Swatch>()
    .Set(new PaletteRef { Value = BlobRef.Acquire<ColorPalette>(World, PaletteIds.Warm) });

// Reading in a system
ref readonly var paletteRef = ref entity.Component<PaletteRef>(World).Read;
ColorPalette palette = paletteRef.Value.Get(World);
```

### Storing native collections

Unity native containers (`NativeList<T>`, `NativeHashMap<K, V>`, etc.) cannot sit directly in a component. Prefer [`FixedList32<T>` / `FixedArray32<T>`](../advanced/fixed-collections.md) for bounded inline data or [`TrecsList<T>` / `TrecsArray<T>` / `TrecsDictionary<TKey, TValue>`](dynamic-collections.md) for heap-backed dynamic collections. When you specifically need a Unity `NativeList<T>`, store it behind a `NativeHeapPtr<NativeList<T>>`.

### Shared pointers and reference counting

`BlobRef<T>` and `NativeBlobRef<T>` are reference-counted. `Clone` increments the reference count and returns another handle to the same blob; each handle must be disposed independently:

```csharp
BlobRef<ColorPalette> first  = BlobRef.Alloc(World, PaletteIds.Warm, BuildWarm());
BlobRef<ColorPalette> second = first.Clone(World); // same blob; refcount = 2
second.Dispose(World); // refcount = 1
first.Dispose(World);  // refcount = 0, blob released from world heap
```

`BlobRef.Acquire(World, blobId)` looks up an existing blob by ID, increments its reference count, and returns a handle. See [Shared Heap Data — Pattern B](shared-heap-data.md#pattern-b-look-up-by-stable-blobid).

### Disposing { #cleanup-is-manual-for-entity-owned-pointers }

Persistent (World-scoped) pointers must be disposed manually — Trecs never auto-frees them when an entity is removed:

```csharp
queueRef.Dispose(World);
paletteRef.Dispose(World); // decrements refcount; releases when it hits zero
```

For entity-owned handles, dispose them in an `[OnRemoved]` callback:

```csharp
[RunInBurst]
public partial class TrailCleanupSystem : ISystem
{
    [OnRemoved]
    [ForEachEntity(typeof(DynamicCollectionsTags.TrecsListTrail))]
    static void OnTrailRemoved(in TrailTrecsList trail, WorldAccessor world)
    {
        trail.Value.Dispose(world);
    }
}
```

For managed handles (`ObjectRef<T>`, `BlobRef<T>`), use an instance `[OnRemoved]` method or a `World.Events` observer (see [Sample 10 — Dynamic Collections](../samples/10-dynamic-collections.md) and [Entity Events](../entity-management/entity-events.md)).

!!! warning
    Forgetting to dispose persistent pointers leaks heap slots for the lifetime of the world. `NativeHeap` reports leaks at world shutdown in the Unity Editor (`ENABLE_UNITY_COLLECTIONS_CHECKS`); managed and shared heaps log warnings whenever `WorldSettings.MinLogLevel` permits warnings. Exhausting the native heap's side-table index space throws in every build.

### Pointers in jobs

Only native handles (`NativeHeapPtr<T>` and `NativeBlobRef<T>`) work inside Burst jobs. Pass `in ConcurrentWorld` directly to `Read` or `Write`:

```csharp
[ForEachEntity(typeof(SampleTags.Character), typeof(SampleTags.NativeFollower))]
[WrapAsJob]
static void Execute(in NativeHeightmapRef heightmap, ref Position position, in ConcurrentWorld world)
{
    ref readonly var data = ref heightmap.Value.Read(world).Value;
    position.Value.y = HeightmapBuilder.SampleNative(in data, position.Value.x, position.Value.z);
}
```

Mutating a `NativeHeapPtr<T>` requires writable access to the owning component (`ref`), because `Write` is a `this ref` extension — see the [Gotchas entry](../guides/gotchas.md#mutating-a-nativeheapptrt-needs-write-access-to-the-owning-component).

## Input-scoped pointers and arrays { #input-pointer-types }

When an `[Input]` component needs variable-length or heap-allocated data — a command list, a network packet, or a shared asset — allocate it in **Input scope** using the `AllocInput` / `AcquireInput` factories on the same pointer types or on `TrecsArray<T>`.

Input-scoped allocations are **read-only** after allocation, have **no `Dispose`**, and are **freed automatically** when the input frame retires.

| Handle type | Input factory | Use case |
|-------------|---------------|----------|
| `NativeHeapPtr<T>` (`T : unmanaged`) | `NativeHeapPtr.AllocInput(World, in value)` | Owned unmanaged payload (Burst-readable). |
| `TrecsArray<T>` (`T : unmanaged`) | `TrecsArray.AllocInput(World, span / list / length)` | Variable-length array of unmanaged items (Burst-readable). Serializes only the live elements. |
| `NativeBlobRef<T>` (`T : unmanaged`) | `NativeBlobRef.AllocInput` / `AcquireInput` / `TryGetInput` | Shared immutable unmanaged blob for the frame (Burst-readable). |
| `BlobRef<T>` (`T : class`, `[Immutable]`) | `BlobRef.AllocInput` / `AcquireInput` / `TryGetInput` | Shared immutable managed object for the frame. |
| `ObjectRef<T>` (`T : class`) | `ObjectRef.AllocInput(World, value)` | Pool-managed object backed by an `ITrecsPoolManager`. |

### Allocating and reading input payloads

```csharp
partial struct TestInputArray : IEntityComponent
{
    public TrecsArray<int> Items;
}

[ExecuteIn(SystemPhase.Input)]
partial class PushInputSystem : ISystem
{
    public void Execute()
    {
        var items = TrecsArray.AllocInput<int>(World, new List<int> { 1, 2, 3 });
        World.AddInput(World.GlobalEntityHandle, new TestInputArray { Items = items });
    }
}

[RunInBurst]
partial struct ReadInputSystem : ISystem
{
    public void Execute()
    {
        var items = World.GlobalComponent<TestInputArray>().Read.Items.Read(World);
        int sum = 0;
        foreach (var item in items)
            sum += item;
    }
}
```

Input-scoped native handles (`NativeHeapPtr<T>`, `NativeBlobRef<T>`, `TrecsArray<T>`) are read via `.Read(world)` on the main thread (C# or Burst) or `.Read(concurrentWorld)` in Burst jobs. Calling `Write`, `Set`, or `Dispose` on an input-scoped handle throws `InvalidOperationException` when safety checks are enabled.

### Validation rules for `[Input]` components

- **Input scope required (runtime check):** Passing a persistent (World-scoped) or `BlobCache`-scoped handle into `AddInput` is caught by `InputHandleValidator<T>` when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled.
- **No `TrecsList<T>` inside `[Input]` components (`TRECS122`):** Use `TrecsArray<T>` with `TrecsArray.AllocInput` (or a fixed collection) instead.
- **`MissingInputBehavior.Retain` is incompatible with pointer and `TrecsArray<T>` fields (`TRECS123`):** Retaining the previous frame's handle would reference storage freed when that frame retired. Use `MissingInputBehavior.Reset` instead.

## See also

- [Shared Heap Data](shared-heap-data.md) — seeder patterns, `[Immutable]`, and `BlobId` strategies.
- [Dynamic Collections](dynamic-collections.md) — `TrecsList<T>`, `TrecsArray<T>`, and `TrecsDictionary<TKey, TValue>`.
- [Input System](../core/input-system.md) — `[Input]` components, `AddInput`, and recording / replay.
- [Sample 10 — Dynamic Collections](../samples/10-dynamic-collections.md) — per-entity `ObjectRef<T>`, `TrecsList<T>`, and `TrecsArray<T>`.
- [Sample 14 — Blob Seed Pattern](../samples/14-blob-seed-pattern.md) — `BlobRef<T>` seeding with stable `BlobId`s.
- [Sample 17 — Heightmap Blobs](../samples/17-heightmap-blobs.md) — managed and Burst-job `NativeBlobRef<T>` flavors.
