# Dynamic Collections

!!! warning "Experimental"
    The Trecs dynamic-collection family is experimental — API and backing-storage details may change in future 0.x releases.

## Why native collections can't sit directly in a component

Native collection types (`NativeList<T>`, `NativeHashMap<K,V>`, `NativeQueue<T>`, etc.) hold a direct pointer to a memory address. Trecs serializes components as raw memory and expects them to be self-contained — a bare `NativeList` field would write its pointer bytes, not the elements behind them, and snapshots/recordings would silently drop the contents.

```csharp
public partial struct CCollisionPairBuffer : IEntityComponent
{
    // Don't do this — the NativeList pointer won't survive serialization
    public NativeList<CollisionPair> Value;
}
```

For collections with known bounds, [`FixedList2<T>`–`FixedList256<T>`](../advanced/fixed-collections.md) are usually simplest — they store data inline in the component and need no manual disposal.

For dynamically-sized data, Trecs provides its own collection types: `TrecsList<T>`, `TrecsArray<T>`, and `TrecsDictionary<TKey, TValue>`. Their backing storage lives on a dedicated native heap that Trecs walks during snapshot, recording, and playback, so the contents round-trip automatically alongside the component bytes — no `NativeHeapPtr` wrapper or custom serializer needed.

## Common patterns

All three collection types share these traits:

- **Handle-sized structs.** The struct on the component is a lightweight handle (4–8 bytes). Backing data lives on the world's native heap.
- **Allocation and disposal require `WorldAccessor`.** `Alloc`, `Dispose`, and handle-level `EnsureCapacity` run on the main thread (in C# or Burst) via `WorldAccessor` (not `ConcurrentWorld`).
- **One view type for every thread.** `Read(world)` and `Write(world)` take `in ConcurrentWorld` (with implicit conversion from `WorldAccessor`), so `TrecsListRead<T>`, `TrecsListWrite<T>`, `TrecsDictionaryRead`, `TrecsDictionaryWrite`, and the `TrecsArray` views work identically in C#, Burst, and parallel jobs.
- **Growable in jobs.** `TrecsListWrite<T>` and `TrecsDictionaryWrite<TKey, TValue>` grow on overflow — including inside parallel jobs — by allocating a per-thread detached block that the heap adopts into its pages at the next phase boundary in handle order. The handle never changes. `AddNoResize` (and `TryAddNoResize` / `GetOrAddNoResize` on dictionaries) skip the capacity check when pre-sized.
- **One heap slot per collection.** Header and elements share one block. Capacity fills the slot, so `Alloc` with capacity `0` still holds a few small elements.
- **Manual disposal.** Persistent collections are not auto-freed when an entity is removed. Dispose them in an `[OnRemoved]` callback — see [Pointers — cleanup is manual](pointers.md#cleanup-is-manual-for-entity-owned-pointers).
- **`Write` is a `this ref` extension.** The call site needs a writable reference to the handle — same rule as [the gotcha for `NativeHeapPtr<T>`](../guides/gotchas.md#mutating-a-nativeheapptrt-needs-write-access-to-the-owning-component).

## `TrecsList<T>`

A growable list of unmanaged values. 4-byte handle.

```csharp
public partial struct CCollisionPairBuffer : IEntityComponent
{
    public TrecsList<CollisionPair> Value;
}
```

### Allocating

```csharp
var list = TrecsList.Alloc<CollisionPair>(World, initialCapacity: 16);

World.AddEntity<MyTag>()
    .Set(new CCollisionPairBuffer { Value = list });
```

### Reading and writing

```csharp
// Main thread
ref readonly var entry = ref list.Read(World)[0];

var write = list.Write(World);
write.Add(new CollisionPair(a, b));
write[0] = updatedEntry;
write.RemoveAtSwapBack(2);
write.Clear();
```

Inside a Burst job:

```csharp
[ForEachEntity(typeof(MyTag))]
[WrapAsJob]
static void Execute(ref CCollisionPairBuffer buf, in ConcurrentWorld world)
{
    var write = buf.Value.Write(world);
    write.Add(/* ... */);
}
```

### Capacity and operations

`Add` doubles capacity on overflow on both the main thread and inside Burst jobs (with detached blocks adopted at the next phase boundary in deterministic handle order). `TrecsListWrite<T>` also supports `Insert`, `RemoveAt`, `RemoveAtSwapBack`, `Sort`, `EnsureCapacity`, and `foreach` (`ref var` on write, `ref readonly var` on read).

## `TrecsArray<T>`

A fixed-size array of unmanaged values (8-byte handle storing handle + length). Length is fixed at allocation and never grows — use it when the element count is known at allocation time but too large to inline via `FixedArray256<T>`. Allocating length `0` returns a null handle (`Length == 0`, no heap slot allocated), and disposing a null `TrecsArray<T>` is a no-op.

```csharp
public partial struct CWaypoints : IEntityComponent
{
    public TrecsArray<float3> Value;
}
```

### Allocating

```csharp
var arr = TrecsArray.Alloc<float3>(World, length: 64);

World.AddEntity<MyTag>()
    .Set(new CWaypoints { Value = arr });
```

### Reading and writing

```csharp
// Main thread or job
var read = arr.Read(World);
ref readonly var point = ref read[0];
ReadOnlySpan<float3> span = read.AsSpan();

var write = arr.Write(World);
write[0] = new float3(1, 2, 3);
```

`TrecsArrayRead<T>` and `TrecsArrayWrite<T>` work on both the main thread and in Burst jobs, supporting indexed access and `foreach` (plus `AsSpan()` on read). There is no `Add` or `Remove`.

### Input-scoped arrays (`TrecsArray.AllocInput`)

`TrecsArray<T>` also serves as Trecs's variable-length array type inside [`[Input]` components](../core/input-system.md). Allocate from an `Input`-phase system using `TrecsArray.AllocInput<T>` (copying a `ReadOnlySpan<T>`, `IReadOnlyList<T>`, or filling an out `Span<T>`). Input-scoped arrays are read-only, readable in Burst via `.Read(World)`, serialize only their live elements, require no `Dispose` (freed when the input frame retires), and cannot be used with `MissingInputBehavior.Retain` (`TRECS123`). See [Pointers — input-scoped pointers and arrays](pointers.md#input-pointer-types).

## `TrecsDictionary<TKey, TValue>`

A growable hash dictionary. 4-byte handle. Keys must implement `IEquatable<TKey>`.

```csharp
public partial struct CInventory : IEntityComponent
{
    public TrecsDictionary<int, int> Value;  // item ID → count
}
```

### Allocating

```csharp
var dict = TrecsDictionary.Alloc<int, int>(World, initialCapacity: 8);

World.AddEntity<MyTag>()
    .Set(new CInventory { Value = dict });
```

### Reading and writing

```csharp
// Main thread
var read = dict.Read(World);
if (read.TryGetValue(itemId, out int count)) { /* ... */ }

var write = dict.Write(World);
write.Add(itemId, 5);
write[itemId] = 10;
write.Remove(itemId);
write.Clear();
```

Other operations: `TryAdd`, `Set` (update existing key), `GetOrAdd` (get-or-create returning `ref TValue`), `GetValueByRef`, `Remove(key, out TValue)`, `EnsureCapacity`, `.Keys`, and `foreach` iteration over key-value entries.

Inside a Burst job, `TrecsDictionaryWrite` provides the same API and grows the same way as a list.

### Add vs TryAdd vs Set vs indexer

```csharp
var write = dict.Write(World);

write.Add(42, 100);                   // insert only; throws InvalidOperationException on duplicate when checks are enabled
bool added = write.TryAdd(42, 200);   // insert only; returns false on duplicate
write.Set(42, 300);                   // update only; throws InvalidOperationException if key missing when checks are enabled
write[99] = 500;                      // add-or-update (most permissive)
```

Both `Add` and `Set` checks are gated by `ENABLE_UNITY_COLLECTIONS_CHECKS` and `UNITY_DOTS_DEBUG`.

### Index-based access

For advanced patterns — e.g., correlating a dictionary entry with data in a parallel array — use the dense-array index API:

```csharp
var write = dict.Write(World);
if (write.TryGetIndex(key, out int idx))
{
    ref var val = ref write.GetValueAtIndex(idx);
    val.Score += 10;
}
```

## Disposing

All three persistent collection types must be disposed manually via a `WorldAccessor` — for example, in a Burst-compiled static [`[OnRemoved]`](../entity-management/entity-events.md) callback on a system:

```csharp
[OnRemoved]
[ForEachEntity(MatchByComponents = true)]
static void OnEntityRemoved(
    in CCollisionPairBuffer buf,
    in CWaypoints waypoints,
    in CInventory inv,
    WorldAccessor world)
{
    buf.Value.Dispose(world);
    waypoints.Value.Dispose(world);
    inv.Value.Dispose(world);
}
```

Forgetting to dispose leaks heap slots for the lifetime of the world; `NativeHeap` reports leaks at world shutdown in the Unity Editor (`ENABLE_UNITY_COLLECTIONS_CHECKS`).

## Choosing the right collection

| Use | When |
|---|---|
| [`FixedList2<T>`–`FixedList256<T>` / `FixedArray2<T>`–`FixedArray256<T>`](../advanced/fixed-collections.md) | Known small upper bound. Inline, no disposal. |
| `TrecsArray<T>` | Fixed length known at allocation time, too large to inline (or variable-length `[Input]` arrays via `AllocInput`). |
| `TrecsList<T>` | Variable per-entity count. |
| `TrecsDictionary<TKey, TValue>` | Key-value lookups. |
| `ObjectRef<List<T>>` | Managed element types (classes, strings). Main-thread only. Needs a registered `ISerializer<T>` — see [Serialization](serialization.md). |
