# Migrating from 0.3 to 0.4

Trecs 0.4 introduces Burst-compiled struct systems, declarative Burst entity callbacks, frame event hooks, a single unified `WorldAccessor` handle, and a simplified 4-type heap pointer model. This guide covers the breaking changes and how to update existing 0.3 code.

## 1. Unified world handles and access types

`WorldAccessor` is now a `readonly struct` that works in both C# and Burst on the main thread. `NativeWorldAccessor` has been renamed to `ConcurrentWorld`, and `WorldAccessor` converts to it implicitly, so APIs usable on any thread now take `in ConcurrentWorld`.

| 0.3 | 0.4 |
|-----|-----|
| `WorldAccessor` (class, `!= null`) | `WorldAccessor` (`readonly struct`, `.IsCreated`) |
| `NativeWorldAccessor` | `ConcurrentWorld` |
| `world.ToNative()` | `world.ToConcurrent()` |
| `NativeComponentRead<T>` / `NativeComponentWrite<T>` | `ComponentRead<T>` / `ComponentWrite<T>` |
| `NativeComponentBufferRead<T>` / `Write<T>` | `ComponentBufferRead<T>` / `Write<T>` |
| `NativeComponentLookupRead<T>` / `Write<T>` | `ComponentLookupRead<T>` / `Write<T>` |
| `NativeEntityHandleBuffer` | `EntityHandleBuffer` |
| `NativeEntityInitializer` / `NativeAnonymousEntityInitializer` | `EntityInitializer` / `AnonymousEntityInitializer` |
| `NativeSetCommandBuffer<T>` | `SetCommandBuffer<T>` |
| `NativeSetRead<T>` | `JobSetRead<T>` |
| `NativeEntitySetIndices<T>` | `JobSetIndices<T>` |
| `NativeSetAccessor<T>` | `DeferredSetAccessor<T>` |

**What to update:**
- Replace `accessor != null` / `accessor == null` with `accessor.IsCreated` / `!accessor.IsCreated`.
- Rename `NativeWorldAccessor` parameters in jobs to `ConcurrentWorld`, and rename `ToNative()` to `ToConcurrent()`.
- Drop the `Native` prefix from the job access types listed above.
- Remove any `.Dispose()` calls on `ComponentLookupRead<T>`, `ComponentLookupWrite<T>`, and `<Aspect>.NativeFactory` — lookups now read the live component table and are no longer `IDisposable`.

## 2. Heap pointers collapsed from 10 types to 4

The separate persistent, input, and `BlobCache` pointer types have been unified into four 4-byte handle types whose scope (World, Input, or `BlobCache`) is encoded in the handle itself. Input-scoped arrays now use `TrecsArray<T>`.

| 0.3 | 0.4 |
|-----|-----|
| `SharedPtr<T>` / `BlobPtr<T>` (heap) | `BlobRef<T>` |
| `NativeSharedPtr<T>` / `NativeBlobPtr<T>` | `NativeBlobRef<T>` |
| `UniquePtr<T>` | `ObjectRef<T>` |
| `NativeUniquePtr<T>` | `NativeHeapPtr<T>` |
| `InputSharedPtr<T>` | `BlobRef<T>` via `BlobRef.AllocInput` / `AcquireInput` |
| `InputNativeSharedPtr<T>` | `NativeBlobRef<T>` via `NativeBlobRef.AllocInput` / `AcquireInput` |
| `InputUniquePtr<T>` | `ObjectRef<T>` via `ObjectRef.AllocInput` |
| `InputNativeUniquePtr<T>` | `NativeHeapPtr<T>` via `NativeHeapPtr.AllocInput` |
| `InputNativeArrayPtr<T>` | `TrecsArray<T>` via `TrecsArray.AllocInput` |
| `BlobRef<T>` (in-blob relative pointer) | `BlobPtr<T>` |

**What to update:**
- Rename pointer types and static factory calls according to the table above.
- In `BlobBuilder` structs, rename single-element relative pointer fields from `BlobRef<T>` to `BlobPtr<T>`.
- `TRECS121` has been removed because the same handle types now serve both persistent and input scopes; non-input handles passed to `AddInput` are caught at runtime when checks are enabled.

## 3. Burst is opt-in for systems

Without an opt-in attribute, systems and their `[WrapAsJob]` methods now run in C#.

**What to update:**
- Add `[RunInBurst]` (or `[BurstCompile]`) to individual systems that should compile with Burst, or enable Burst assembly-wide:

```csharp
[assembly: TrecsSourceGenSettings(BurstByDefault = true)]
```

- Use `[RunInBurst(false)]` on a system or method to keep specific code in C# when `BurstByDefault = true` is set.
- Do not place `[BurstCompile]` directly on `[WrapAsJob]`, entity callback, or frame event hook methods (now rejected by `TRECS134`); use `[RunInBurst]` instead. `[BurstCompile]` on a standalone `static` helper method inside a system still makes it a Burst direct call.

## 4. `Rng` is a value type returned by `ref`

`World.Rng`, `World.FixedRng`, and `World.VariableRng` now return `ref Rng`.

```csharp
// 0.3 — worked because Rng was a class
var rng = World.Rng;

// 0.4 — copies the struct and never advances the world's stream!
// Write this instead:
ref var rng = ref World.Rng;
```

Also pass a seed when constructing a standalone stream (`new Rng(seed)`); `default(Rng)` / `new Rng()` has an all-zero state and throws on draw when checks are enabled.

## 5. Heap collections: unified views and `WorldAccessor` allocation

- The separate managed and native view types for `TrecsList<T>` and `TrecsDictionary<TKey, TValue>` have been merged into a single `Read` and `Write` view per collection that works on every thread.
- `Alloc`, `Dispose`, and handle-level `EnsureCapacity` on `TrecsList`, `TrecsDictionary`, `TrecsArray`, and `NativeHeapPtr` now require a `WorldAccessor` (main thread), while `Read` and `Write` take `in ConcurrentWorld`.
- `NativeHeap` snapshots moved to serialization version 5; snapshots saved with 0.3 containing native heap data do not load in 0.4.

## 6. Job interfaces and parallel lookup rules

- Source generation now adds `IWorldJob` or `IWorldJobFor` to Trecs job structs rather than Unity's `IJob` or `IJobFor`. Remove `: IJob`, `: IJobFor`, and `: IJobParallelForDefer` from Trecs job structs and schedule them through the generated `Schedule`, `ScheduleParallel`, and `Run` methods. (`TRECS072` has been removed; every custom parallel job now receives deferred-count `ScheduleParallel` overloads automatically.)
- Group jobs within a single `[ForEachEntity]` schedule no longer serialize against each other on `[FromWorld]` lookups. Two entities in different groups of the same schedule must not write the same lookup target or read through a lookup what another entity in that schedule writes. External Unity containers written across groups in such a job now need `[NativeDisableContainerSafetyRestriction]`.

## 7. Safety checks, exceptions, and profiling defines

- `TrecsAssert` and runtime safety checks now compile in only when `ENABLE_UNITY_COLLECTIONS_CHECKS` (Unity Editor) or `UNITY_DOTS_DEBUG` (opt-in player define) is set, rather than `DEBUG`. Development player builds run without safety-check overhead unless `UNITY_DOTS_DEBUG` is added.
- Failed assertions and safety checks throw `InvalidOperationException` in both C# and Burst. `TrecsException` is reserved for external data validation (snapshots, recordings, and blobs), which runs in every build.
- `TrecsDebugAssert` has been merged into `TrecsAssert` (replace `TrecsDebugAssert.Throws` with NUnit's `Assert.Catch`), and `TRECS_INTERNAL_CHECKS` has been removed.
- Per-worker job profiling now checks `TRECS_IS_PROFILING` instead of `SVKJ_IS_PROFILING`.

## 8. Recording APIs and build-time template checks

- Public recording and snapshot types (`TrecsRecordingSession`, `TrecsRecordingSessionRegistry`, `TrecsRewindBuffer`, `GameStateMode`, `BundleRecorder`, `BundleReplayer`, `RecordingBundle`, `RecordingBundleSerializer`, `SnapshotSerializer`, and related settings/metadata types) have been promoted from `Trecs.Internal` to `Trecs`. Update `using Trecs.Internal;` where it was only imported for recording APIs.
- Declaring a duplicate component in a template now throws during `WorldBuilder.Build()` instead of when adding an entity.
