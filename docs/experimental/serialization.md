# Serialization

!!! warning "Experimental"
    The custom-serializer surface on this page (`ISerializer<T>`, `IComponentArraySerializer<T>`, `SerializerRegistry`, `ComponentArraySerializerRegistry`) is experimental and may change in future 0.x releases.

Components are unmanaged structs, so they round-trip to bytes automatically — the framework treats them as plain memory. The two cases where you write serialization code yourself are:

1. A component points at a **managed class** on the unique heap via [`ObjectRef<T>`](pointers.md) (such as a `Queue<float3>`, `List<T>`, or custom class containing reference types). Register an `ISerializer<T>` against [`world.SerializerRegistry`](#registering-the-registry). (Shared blobs behind `BlobRef<T>` serialize only their `BlobId` in world snapshots — they do not need an `ISerializer<T>` for world snapshots.)

2. A component holds an **unmanaged native container** like `UnsafeHashMap<TKey,TValue>` or `UnsafeList<T>`, or you want to **skip** serializing the component entirely (transient single-frame state, runtime handles to reset on load). Register an `IComponentArraySerializer<T>` against [`world.ComponentArraySerializerRegistry`](#custom-component-array-serialization).

For everything else there is nothing to do — the [Trecs Player window](../editor-windows/player.md) records, scrubs, and replays world state without any setup beyond the world itself.

## Registering serializers { #registering-the-registry }

Every `World` owns a `SerializerRegistry`, pre-populated with built-in primitive, math, ECS, `Rng`, and recording-metadata serializers. Add custom serializers via `world.SerializerRegistry` (or `WorldBuilder.RegisterSerializer<TSerializer>()` / `RegisterSerializer(ISerializer)`) before `world.Initialize()`:

```csharp
var world = new WorldBuilder()
    .AddTemplate(myTemplate)
    .Build();

// Register one ISerializer<T> per managed type you store on the heap:
world.SerializerRegistry.RegisterSerializer(new PatrolRouteSerializer());
world.SerializerRegistry.RegisterSerializer(new QueueSerializer<Vector3>());

world.Initialize();
```

You can also register them up front on the builder:

```csharp
var world = new WorldBuilder()
    .AddTemplate(myTemplate)
    .RegisterSerializer(new PatrolRouteSerializer())
    .RegisterSerializer(new QueueSerializer<Vector3>())
    .BuildAndInitialize();
```

If a type is blittable (no managed fields), register `Trecs.Serialization.BlitSerializer<T>` directly; for enums, register `Trecs.Serialization.EnumSerializer<T>`. Common primitives (`int`, `float`, `string`, `Vector3`, `quaternion`, and `Rng`) are pre-registered.

For common collections, `Trecs.Serialization` ships generic closed-type serializers — including `ListSerializer<T>`, `ListBlitSerializer<T>`, `QueueSerializer<T>`, `ArraySerializer<T>`, `BlitArraySerializer<T>`, `IterableHashSetSerializer<T>`, `IterableDictionarySerializer<TKey, TValue>`, `IterableDictionaryUnmanagedSerializer<TKey, TValue>`, `NativeArraySerializer<T>`, `NativeListSerializer<T>`, and `UnsafeListSerializer<T>`. Register the closed type once (for example, `new QueueSerializer<float3>()`) and write a custom `ISerializer<T>` only for types not covered by the built-in ones.

## Authoring a custom serializer

Implement `ISerializer<T>` with paired `Serialize` and `Deserialize` methods. The binary format is purely positional — `Deserialize` must call readers in the exact same order as `Serialize` calls writers.

As an example, take a mutable managed class holding a list of waypoints, allocated via `ObjectRef.Alloc(world, value)` and stored on a component as `ObjectRef<PatrolRoute>`:

```csharp
public class PatrolRoute
{
    public List<Vector3> Waypoints;
    public float Speed;
}

public sealed class PatrolRouteSerializer : ISerializer<PatrolRoute>
{
    public void Serialize(in PatrolRoute value, ISerializationWriter writer)
    {
        writer.Write("count", value.Waypoints.Count);
        foreach (var waypoint in value.Waypoints)
        {
            writer.Write("waypoint", waypoint);
        }
        writer.Write("speed", value.Speed);
    }

    public void Deserialize(ref PatrolRoute value, ISerializationReader reader)
    {
        value ??= new PatrolRoute { Waypoints = new() };
        var count = reader.Read<int>("count");
        value.Waypoints.Clear();
        for (int i = 0; i < count; i++)
        {
            value.Waypoints.Add(reader.Read<Vector3>("waypoint"));
        }
        value.Speed = reader.Read<float>("speed");
    }
}
```

!!! note "Field names are debug-only"
    The `name` arguments to `writer.Write` / `reader.Read` are **not** persisted — they only surface in debug memory tracking and desync diagnostics. Reads must match writes by position, not by name.

When implementing `ISerializer<T>` for a value type (for example, a struct nested inside another serializer or wrapped in `PerEntityComponentArraySerializer<T>`), omit the `??=` line and populate fields directly. Note that `ObjectRef<T>` and `BlobRef<T>` constrain `where T : class`.

## Versioning

If the type's shape changes between releases, bump a version on the write side and branch on `reader.Version` to keep loading older saves:

```csharp
public void Deserialize(ref PatrolRoute value, ISerializationReader reader)
{
    value ??= new PatrolRoute { Waypoints = new() };
    var count = reader.Read<int>("count");
    value.Waypoints.Clear();
    for (int i = 0; i < count; i++)
    {
        value.Waypoints.Add(reader.Read<Vector3>("waypoint"));
    }
    value.Speed = reader.Read<float>("speed");

    // v2 added the Reverse flag; older saves default it to false.
    value.Reverse = reader.Version >= 2 && reader.Read<bool>("reverse");
}
```

`ISerializationWriter.Version` is available on the write side for the symmetric branch.

## Custom component-array serialization

`ISerializer<T>` covers managed types on the heap. `IComponentArraySerializer<T>` covers the other side: overriding how the framework serializes the **array of values** for one specific component type during snapshots, recordings, and checksums.

Three common reasons to register one:

- **Skip a component entirely.** Transient single-frame state — collision scratchpads, broadphase buffers, debug overlays — that you don't want to persist and don't want contributing to determinism checksums.
- **Reset on load instead of restoring.** Runtime handles (physics simulations, audio voices, third-party engine objects) where serializing the internal state isn't possible or meaningful; on deserialize you reinitialize a fresh handle.
- **Walk a native container.** A component holding an `UnsafeHashMap<K,V>`, `UnsafeList<T>`, or similar — these can't be byte-blitted because their backing memory lives outside the component struct.

Every `World` exposes a `ComponentArraySerializerRegistry` for this:

```csharp
world.ComponentArraySerializerRegistry.Register(new MyPhysicsWorldSerializer());
```

The interface hands you a `NativeList<T>` view of the component values for the partition being serialized — a familiar, Burst-compatible Unity Collections type. The framework owns the entry count (every component array in a partition has the same length, one entry per entity) and writes it for you, so you only deal with per-element data:

```csharp
public interface IComponentArraySerializer<T> where T : unmanaged, IEntityComponent
{
    void PrepareSerialize(NativeList<T> values, long flags) { }
    void Serialize(NativeList<T> values, ISerializationWriter writer);
    void Deserialize(NativeList<T> values, int requiredCount, ISerializationReader reader);
}
```

On `Serialize`, `values.Length` equals the current entity count. On `Deserialize`, `values.Length` is the **live world's** current count and `requiredCount` is the count the array must have on return — you decide how to reconcile (preserve in place when counts match, resize-and-default-init, dispose-and-rebuild, etc.). The dispatcher asserts `values.Length == requiredCount` after you return.

`PrepareSerialize` is optional. Before writing begins, Trecs invokes `PrepareSerialize` on every array serializer in serialization order so you can schedule background copy or compression jobs and complete them when `Serialize` runs. The `values` buffer does not change between the two calls, and `flags` carries the writer's `Flags`.

### Skipping a component entirely

The skip case ships as a one-liner. `SkipComponentSerializer<T>` skips writing and reading element values and leaves the live array untouched on load:

```csharp
using Trecs.Serialization;

world.ComponentArraySerializerRegistry.Register(new SkipComponentSerializer<CBroadphaseScratch>());
world.ComponentArraySerializerRegistry.Register(new SkipComponentSerializer<CDebugOverlay>());
```

Because zero element bytes are written (only the entry count and a header bit), the component's values do not affect the determinism checksum, keeping transient per-frame state out of recordings.

The framework still writes the entry **count** (a single `int`) for every component array, and `SkipComponentSerializer<T>` asserts on load that `requiredCount` matches the live array's length. A snapshot taken when a partition had _N_ entities must be restored into a live world where that partition also has _N_ entities. If the counts diverge — e.g. the user added more entities of that template between save and load — the deserialize throws. Without this check the skipped component array would silently desync from the rest of the partition, corrupting entity-component lookups downstream.

`SkipComponentSerializer<T>` is right for the in-session save/restore case, where the same entities exist on both sides and you want to preserve their runtime state. For fresh-load-from-disk scenarios — where the live world starts empty and the snapshot brings the entities into existence — use `DefaultValueComponentSerializer<T>` instead:

```csharp
world.ComponentArraySerializerRegistry.Register(new DefaultValueComponentSerializer<CMyTransient>());
```

It also writes nothing per element, but on load **resizes** the array to `requiredCount` and zero-inits every entry. The values still contribute nothing to the stream's bytes (the checksum hash skips them too), but they're regenerated to `default(T)` on load rather than asserting on a count mismatch. Use it for components whose entries the runtime re-initializes from elsewhere (system init, OnAdded handlers, the next tick's update) — _not_ for components whose live runtime state is the source of truth.

### Reusing an `ISerializer<T>` for per-element dispatch

When you already have an `ISerializer<T>` for a component type — for example a versioned per-element format used elsewhere — wrap it in `PerEntityComponentArraySerializer<T>` rather than copying the logic into a new `IComponentArraySerializer<T>`:

```csharp
world.ComponentArraySerializerRegistry.Register(
    new PerEntityComponentArraySerializer<CMyComponent>(new MyComponentSerializer()));
```

The framework still owns the count; the inner `ISerializer<T>` is called once per entity. This costs one virtual call per entity vs. one per array — fine for snapshots and recordings, but prefer a dedicated `IComponentArraySerializer<T>` (one loop, no inner virtual dispatch) on hot rollback paths over large groups.

### Conditional skipping (flag-based)

To exclude a component's data from specific serialization contexts — while still serializing them normally in others — define a user flag at `SerializationFlags.FirstUserBitIndex` or higher and branch on `writer.HasFlag(...)`:

```csharp
// Define a user flag
public static class MyAppFlags
{
    public const long IsForChecksum = 1L << (SerializationFlags.FirstUserBitIndex + 0);
}

public void Serialize(NativeList<CMyComponent> values, ISerializationWriter writer)
{
    if (writer.HasFlag(MyAppFlags.IsForChecksum))
    {
        return; // skip per-element data; the framework still writes the count
    }
    for (int i = 0; i < values.Length; i++) { /* normal writes */ }
}
```

Pass the flag when creating the writer for that context. The read side only needs a symmetric branch if the same flag combination is ever deserialized.

### Reset on load

When a component wraps a runtime handle that should be reinitialized rather than restored, write nothing on `Serialize` and reset the existing instance in place on `Deserialize` — keeping the handle's native allocations intact:

```csharp
public sealed class PhysicsWorldSerializer : IComponentArraySerializer<CPhysicsWorld>
{
    public void Serialize(NativeList<CPhysicsWorld> values, ISerializationWriter writer) { }

    public void Deserialize(
        NativeList<CPhysicsWorld> values,
        int requiredCount,
        ISerializationReader reader)
    {
        // Component lives on a single global-template entity, so both
        // values.Length and requiredCount are always 1. Reset the
        // PhysicsWorld in place rather than discarding it and creating a
        // new one — this preserves the handle's existing native allocations.
        values.ElementAt(0).PhysicsWorld.Reset();
    }
}
```

### Walking a native container

For a component with an `UnsafeHashMap<K,V>` (or any other native container the framework can't blit), iterate it explicitly. Use the same write-then-read pattern you'd use for `ISerializer<T>`, but operating over each element of the `NativeList<T>`:

```csharp
public partial struct CCollisionGroup : IEntityComponent
{
    public CollisionTagSet TagSet;
    public UnsafeHashMap<CollisionPair, CollisionInfo> Existing;
}

public sealed class CollisionGroupSerializer : IComponentArraySerializer<CCollisionGroup>
{
    public void Serialize(NativeList<CCollisionGroup> values, ISerializationWriter writer)
    {
        for (int i = 0; i < values.Length; i++)
        {
            ref readonly var group = ref values.ElementAt(i);
            writer.Write("tagSet", group.TagSet);
            writer.Write("pairCount", group.Existing.Count);
            foreach (var kv in group.Existing)
            {
                writer.Write("pair", kv.Key);
                writer.Write("info", kv.Value);
            }
        }
    }

    public void Deserialize(
        NativeList<CCollisionGroup> values,
        int requiredCount,
        ISerializationReader reader)
    {
        // Dispose any native containers the existing elements own before we
        // overwrite the slots, then rebuild from the stream.
        for (int i = 0; i < values.Length; i++)
        {
            values[i].Existing.Dispose();
        }
        values.Resize(requiredCount, NativeArrayOptions.ClearMemory);
        for (int i = 0; i < requiredCount; i++)
        {
            ref var group = ref values.ElementAt(i);
            group.TagSet = reader.Read<CollisionTagSet>("tagSet");
            var pairCount = reader.Read<int>("pairCount");
            group.Existing = new UnsafeHashMap<CollisionPair, CollisionInfo>(pairCount, Allocator.Persistent);
            for (int p = 0; p < pairCount; p++)
            {
                var key = reader.Read<CollisionPair>("pair");
                var info = reader.Read<CollisionInfo>("info");
                group.Existing.Add(key, info);
            }
        }
    }
}
```

The same versioning rules apply as for `ISerializer<T>`: read what you wrote in the same order, branch on `reader.Version` if the layout has changed.

## State outside the world

Some simulation state does not live in components or on the heap: a system's own containers, or a queue one system fills and another drains in a later step. A snapshot cannot see it, so a restore leaves it as it was. Register an `IWorldStateSection` for it, after `WorldBuilder.Build()` and before `world.Initialize()`:

```csharp
public sealed class PendingSpawnsSection : IWorldStateSection
{
    readonly SpawnQueue _queue;

    public PendingSpawnsSection(SpawnQueue queue) => _queue = queue;

    public string Name => "PendingSpawns";

    public void Serialize(ISerializationWriter writer)
    {
        writer.Write("count", _queue.Count);
        foreach (var spawn in _queue)
            writer.Write("spawn", spawn);
    }

    public void Deserialize(ISerializationReader reader)
    {
        _queue.Clear();
        var count = reader.Read<int>("count");
        for (int i = 0; i < count; i++)
            _queue.Add(reader.Read<SpawnRequest>("spawn"));
    }
}

var world = builder.Build();
world.AddStateSection(new PendingSpawnsSection(spawnQueue));
world.Initialize();
```

A state section supports the same optional `PrepareSerialize(long flags)` hook as `IComponentArraySerializer<T>`, invoked before writing starts so background jobs can run and be completed in `Serialize`.

Sections are written after the heaps and system-enable state in registration order, and read back in that same order before `OnDeserializeCompleted` fires. Snapshots, recordings, checksums, and desync dumps all include registered sections.

Snapshot copies and checksums run in background jobs when captured via `SnapshotSerializer.BeginSaveSnapshot` (`PendingSnapshot`). All external data validation (format version, section layout, and heap snapshot bounds) runs in every build — including Release — and throws `TrecsException` on corrupt or incompatible data (`ISerializationReader.FormatVersion` exposes the wire format version, currently `3`, and `PayloadHeader.Peek` inspects headers without loading).

`Name` identifies the section: a hash of it is written ahead of the section's data and checked on load, and it scopes the section in flat-path dumps. Names must be unique per world, and must not change while saved snapshots still need to load.

A snapshot must be loaded into a world that registers the same sections in the same order; a different count, or a different name at the same position, fails the load with a `SerializationException`. A section's own layout versions like a serializer's: branch on `reader.Version`.

Snapshots written before sections existed (serialization format 2) still load into a world without sections. A world with sections refuses them, since they hold no state for its sections.

Prefer components or heap collections where they fit; a section is for state that deliberately stays outside them. Wrapping `WorldStateSerializer` in your own `IWorldStateSerializer` also adds data, but only on the code paths that construct your wrapper — editor tooling such as the Player window builds its own and would miss it.

## Explicit type IDs

By default, Trecs derives type identifiers from `BurstRuntime.GetHashCode32(type)` — a hash of the fully qualified type name. Renaming or moving a type to a different namespace changes the hash and silently corrupts saved files that reference the old ID.

For projects that need guaranteed save-file compatibility across refactors, define `TRECS_REQUIRE_EXPLICIT_TYPE_IDS` in your project's scripting define symbols. With this define:

- Every serialized type must carry a `[TypeId(int)]` attribute with a stable integer ID (for types in external assemblies where you cannot add attributes, call `TypeId.RegisterExplicit<T>(int)` at startup).
- Common primitives, Unity math types, and Trecs internals are pre-registered.
- Generic types compose their ID from the definition's ID and each type argument's ID.
- Types without a `[TypeId]` throw at runtime instead of silently using a name-derived hash.

```csharp
[TypeId(123456)]
public class PatrolRoute { /* ... */ }
```

This makes type identity independent of namespaces and class names — refactors never corrupt save files, and any data-shape changes are handled by versioned custom serializers.

## See also

- [Pointers](pointers.md) — pointer types and which kinds of data need to live on the heap.
- [Trecs Player Window](../editor-windows/player.md) — uses the registered serializers to record, scrub, and replay world state.
- [Sample 10 — Dynamic Collections](../samples/10-dynamic-collections.md) — `ObjectRef<Queue<float3>>` paired with `QueueSerializer<float3>` so the managed trail round-trips through snapshots and recordings.
- [Sample 14 — Blob Seed Pattern](../samples/14-blob-seed-pattern.md) — `BlobRef<ColorPalette>` with stable `BlobId`s (shared blobs serialize only their `BlobId`, not their payload).
