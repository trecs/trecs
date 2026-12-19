# Gotchas

Common mistakes, edge cases, and surprises when building with Trecs. Each entry documents what goes wrong, why, and the fix. For the high-level rules, see [Best Practices](best-practices.md).

## `UnityEngine.Random` or `Time.deltaTime` in fixed update

Both vary across runs and break replay. The simulation desyncs from a recording the moment either is used during a fixed step.

**Fix.** Use `World.Rng` and `World.DeltaTime` (phase-aware). See [Time & RNG](../advanced/time-and-rng.md).

## Copying `World.Rng` by value

`Rng` is a `struct` returned by `ref`. Writing `var rng = World.Rng;` copies the stream locally and never advances the world's RNG, so subsequent ticks draw the exact same sequence. Likewise, `new Rng()` / `default(Rng)` has an all-zero state and throws `InvalidOperationException` on draw when checks are enabled.

**Fix.** Always bind by `ref`: `ref var rng = ref World.Rng;` (or call `World.Rng.Next()` directly), and pass an explicit seed to `new Rng(seed)`.

## Expecting Burst without opting in

In Trecs 0.4+, Burst is opt-in for systems, `[WrapAsJob]` methods, and static entity callbacks. Without `[RunInBurst]`, `[BurstCompile]` on the system type, or `[assembly: TrecsSourceGenSettings(BurstByDefault = true)]`, they execute in managed C#.

**Fix.** Apply `[RunInBurst]` to performance-critical systems (or enable `BurstByDefault = true` at the assembly level). See [Jobs & Burst](../performance/jobs-and-burst.md#opting-into-burst).

## Mutable state stored on a fixed-update system

System fields are not serialized automatically. Mutable state kept on a fixed-update system silently diverges between record and replay.

**Fix.** Store dynamic state in components or register an [`IWorldStateSection`](../experimental/serialization.md) with `world.AddStateSection(...)`. Constructor parameters for immutable configuration and immutable world metadata cached in `OnReady()` (such as a `GroupIndex` or `TagSet`) are safe.

## Mutating a set while iterating it

Using an immediate `Add` / `Remove` / `Clear` on a group of the same set you are iterating via `InSet<T>()` throws `InvalidOperationException` when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled. Without those checks (including Development player builds unless `UNITY_DOTS_DEBUG` is defined), iteration corrupts silently.

**Fix.** Use deferred set operations for changes during iteration, or stage them in a `NativeList<EntityHandle>` and apply them after the loop. See [Sets — Immediate](../entity-management/sets.md#immediate).

## Forgetting to dispose persistent pointers and collections

Persistent (World-scoped) `ObjectRef<T>`, `BlobRef<T>`, `NativeHeapPtr<T>`, `NativeBlobRef<T>`, `TrecsList<T>`, `TrecsArray<T>`, and `TrecsDictionary<TKey, TValue>` handles must be disposed manually. (Input-scoped handles created via `AllocInput` are freed automatically when the input frame retires and must not be disposed.) `NativeHeap` reports leaks at world shutdown in the Unity Editor (`ENABLE_UNITY_COLLECTIONS_CHECKS`); managed and shared heaps log warnings whenever `WorldSettings.MinLogLevel` permits warnings.

**Fix.** Dispose entity-owned handles in an `[OnRemoved]` callback. See [Cleanup is manual for entity-owned pointers](../experimental/pointers.md#cleanup-is-manual-for-entity-owned-pointers).

## Cleaning up an entity inline at the `Remove` call site

`Remove` is deferred — the entity stays in storage until submission at end of fixed step. Any cleanup performed inline beside the `Remove` call (disposing pointers, releasing handles, zeroing fields) happens *before* the entity is actually gone. Systems ordered later in the same step still iterate the entity and read the torn state.

```csharp
// ❌ Cleanup inline, then Remove.
[ForEachEntity(typeof(PatrolTags.Follower))]
void Execute(in Trail trail, EntityHandle entity)
{
    if (!ShouldRemove(entity)) return;
    trail.Value.Dispose(World);   // freed now
    entity.Remove(World);         // ...but entity stays in storage until submission
}

// A system ordered later in the same step still matches the entity
// and reads through the freed Trail pointer (crash or garbage).
```

**Fix.** Move the cleanup into an `[OnRemoved]` callback (or `World.Events` observer). Callbacks fire during submission, after every system's `Execute` for the step, so no system observes the half-cleaned entity. See [Entity Events](../entity-management/entity-events.md).

## Raw native collections in components don't round-trip through save/load

Component serialization copies the raw struct bytes (the blit fast-path). A `NativeList<T>` / `NativeHashMap<K,V>` value is a pointer to externally-allocated storage plus a length. Round-tripping such a component copies the bytes verbatim — the pointer that comes back on load is the previous session's memory address: no longer mapped, freed, or reassigned. Reading the deserialized collection crashes or returns garbage.

**Fix.** Use [Dynamic Collections](../experimental/dynamic-collections.md) (`TrecsList<T>`, `TrecsArray<T>`, `TrecsDictionary<TKey, TValue>`) or register an [`IComponentArraySerializer<T>`](../experimental/serialization.md#custom-component-array-serialization).

## Mutating a `NativeHeapPtr<T>` needs write access to the owning component

```csharp
// ❌ Won't compile: Read returns ref readonly, so the inner
//    NativeHeapPtr field isn't addressable as `this ref`.
ref readonly var buf = ref entity.Component<CScratchBuffer>(World).Read;
buf.List.Write(World).Value.Add(42);

// ✅ Take write access on the component.
ref var buf = ref entity.Component<CScratchBuffer>(World).Write;
buf.List.Write(World).Value.Add(42);
```

This is intentional (and applies equally to `TrecsList<T>.Write`, `TrecsArray<T>.Write`, `TrecsDictionary<TKey, TValue>.Write`, `ObjectRef<T>.Set`, and `FixedList`/`FixedArray` mutating methods): it lets the framework's component-level read/write tracking double as locking for the heap data behind the handle.

**Fix.** Always acquire `.Write` on the owning component before calling `Write` on the handle. Do not copy the handle out of a `.Read` component into a local variable to bypass the compiler error — `.Read` does not wait for concurrent reader jobs.

## Cross-group lookup races in `[ForEachEntity]` jobs

Group jobs within a single `[ForEachEntity]` schedule run concurrently on `[FromWorld]` lookups instead of serializing per group. Two entities in different groups of the same schedule must not write the same lookup target or read through a lookup what another entity in the schedule writes. Safety checks cannot detect cross-entity aliasing through lookups.

**Fix.** Partition lookup targets so each target has at most one writer per schedule, and add `[NativeDisableContainerSafetyRestriction]` to any non-Trecs Unity container written across groups in such a job. See [Parallel group execution with lookups](../advanced/advanced-jobs.md#parallel-group-execution-with-lookups).

## Looking up a fresh `EntityHandle` in the same fixed step

`World.AddEntity<T>()` returns an `EntityInitializer` whose `.Handle` property gives you an `EntityHandle` immediately — but the entity isn't actually created until the next submission. So if this `EntityHandle` is stored in a component, and then another system later in the same step attempts to read via this `EntityHandle`, the lookup fails.

```csharp
// Fixed system A: spawn a child, store its handle on the parent
var childHandle = World.AddEntity<GameTags.Child>().Set(...).Handle;
parent.ChildRef = childHandle;

// Fixed system B (same step, ordered later)
ref readonly var pos = ref parent.ChildRef.Component<Position>(World).Read;  // throws
```

**Fix.** Check `handle.Exists(World)` before dereferencing and skip if false — the handle becomes dereferenceable on the next step, once submission has run.

## Just-spawned entities haven't been fixed-updated when Presentation sees them

An entity spawned during the final fixed step of a `Tick()` is submitted before that frame's `Presentation` phase runs, with no fixed-update step having run on it yet — `Presentation` sees the spawn-time initial values, not post-tick values.

**Fix.** Initialize *everything Presentation reads* at spawn time. If impractical, use an enabled flag defaulting to false, then flip it during fixed update.

## Service-class accessor used during a Fixed system's `Execute`

During a `Fixed`-role system's `Execute`, only that system's own `WorldAccessor` may touch ECS state (components, queries, structural operations, sets, `FixedRng`, job scheduling). Using another accessor — including another `Fixed`-role accessor held by a service, or an `Unrestricted` one — throws `InvalidOperationException` when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled.

```csharp
// ❌ Service holds its own accessor; trips the strict-accessor rule
//    when called from a Fixed system's Execute.
class ScoreService
{
    WorldAccessor _world;

    public ScoreService(World world)
    {
        _world = world.CreateAccessor(AccessorRole.Fixed);
    }

    public void AddPoints(int points) =>
        _world.GlobalComponent<Score>().Write.Value += points;
}

// ✅ Service takes the accessor in; the calling Fixed system passes its own.
class ScoreService
{
    public void AddPoints(WorldAccessor world, int points) =>
        world.GlobalComponent<Score>().Write.Value += points;
}
```

Variable-cadence phases (`EarlyPresentation` / `Presentation` / `LatePresentation`) and observer callbacks (`OnAdded` / `OnRemoved` / `OnMoved`) don't enforce this — services may use their own accessors there. Callbacks fire from inside `Submit`, which runs *between* Fixed-system executes rather than inside one.

**Fix.** Pass the calling system's `WorldAccessor` into the service rather than holding a separate one. Also note that `WorldAccessor` is a `struct` — test validity with `accessor.IsCreated` rather than `!= null`.

## Reading continuous time in fixed update with float-sensitive code

`DeltaTime` / `ElapsedTime` accumulate floating-point error that drifts across machines. For lockstep-deterministic workloads (RTS netcode etc.) this causes desync even when everything else is deterministic.

**Fix.** Configure `new WorldSettings { AssertNoTimeInFixedPhase = true }` on `WorldBuilder.SetSettings(...)` (throws `InvalidOperationException` on `WorldAccessor` when checks are enabled, and returns `float.NaN` in jobs) and use `World.FixedFrame` (a discrete tick counter) as your time source. Only applies to multiplayer games requiring cross-machine sync.

## Main-thread sync mid-phase stalls workers

Main-thread access through `WorldAccessor` (`.Read` / `.Write`) lazily completes conflicting in-flight jobs. Doing this mid-phase while jobs are running stops the job, idles workers, and tanks throughput.

**Fix.** Enable `new WorldSettings { WarnOnJobSyncPoints = true }` to surface mid-phase sync points (works in C# and Burst), and push hot reads/writes into jobs or later in the frame. See [Main-thread sync](../performance/dependency-tracking.md#main-thread-sync).
