
# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

See the [0.3 to 0.4 migration guide](https://trecs.github.io/trecs/guides/migrating-0.4/) for step-by-step upgrade instructions and type rename tables.

### Breaking Changes

- **Unified world handles.** `WorldAccessor` is now a `readonly struct` usable in both C# and Burst on the main thread (check `.IsCreated` instead of `!= null`; members that touch managed state compile in C# only). `NativeWorldAccessor` has been renamed to `ConcurrentWorld` (`world.ToConcurrent()`), and `WorldAccessor` converts to it implicitly so any-thread APIs accept `in ConcurrentWorld`. Job access types drop the `Native` prefix (`ComponentRead`, `ComponentWrite`, `ComponentBufferRead`, `ComponentBufferWrite`, `ComponentLookupRead`, `ComponentLookupWrite`, `EntityHandleBuffer`, `EntityInitializer`, `AnonymousEntityInitializer`, `SetCommandBuffer`), and set job types are renamed (`JobSetRead`, `JobSetIndices`, `DeferredSetAccessor`).
- **Heap pointers collapsed from 10 types to 4.** `SharedPtr`, `NativeSharedPtr`, `UniquePtr`, `NativeUniquePtr`, heap `BlobPtr` / `NativeBlobPtr`, and all `Input*Ptr` types have been replaced by four 4-byte handle types — `BlobRef<T>`, `NativeBlobRef<T>`, `ObjectRef<T>`, and `NativeHeapPtr<T>` — encoding World, Input, and `BlobCache` scopes in `PtrHandle`. Variable-length unmanaged input arrays now use `TrecsArray<T>` via `TrecsArray.AllocInput`. In-blob `BlobRef<T>` has been renamed to `BlobPtr<T>`. `TRECS121` has been retired and replaced by runtime `InputHandleValidator<T>` checks.
- **Burst is opt-in for systems.** Systems, `[WrapAsJob]` jobs, and static entity callbacks now run in C# unless opted in via `[RunInBurst]`, `[BurstCompile]` on the system type, or `[assembly: TrecsSourceGenSettings(BurstByDefault = true)]`.
- **`Rng` is a value type returned by `ref`.** `World.Rng`, `World.FixedRng`, and `World.VariableRng` return `ref Rng`. Copying into a local (`var rng = World.Rng`) draws from a separate copy instead of advancing the world stream — use `ref var rng = ref World.Rng`. `new Rng()` (all-zero state) asserts on draw; construct with an explicit seed.
- **Heap collection views and allocation rules.** Separate managed and native views for `TrecsList<T>` and `TrecsDictionary<TKey, TValue>` have been merged into a single `Read` and `Write` view per collection that works on every thread. `Alloc`, `Dispose`, and handle-level `EnsureCapacity` on `TrecsList`, `TrecsDictionary`, `TrecsArray`, and `NativeHeapPtr` require a `WorldAccessor` (main thread), while `Read` and `Write` take `in ConcurrentWorld`. `NativeHeap` serialization moved to version 5 (older native-heap snapshots do not load).
- **Own job interfaces (`IWorldJob` / `IWorldJobFor`).** Source generation adds `IWorldJob` or `IWorldJobFor` to Trecs job structs instead of Unity's `IJob` or `IJobFor`, so Unity's `Schedule` and `Run` extensions no longer apply. `IJobParallelForDefer` has no effect and `TRECS072` has been removed; every custom parallel job now receives deferred-count `ScheduleParallel` overloads automatically.
- **Safety checks follow Unity Entities defines and throw `InvalidOperationException`.** `TrecsAssert` and runtime safety checks compile in only under `ENABLE_UNITY_COLLECTIONS_CHECKS` (Editor) or `UNITY_DOTS_DEBUG` (opt-in player define), not `DEBUG`, so Development player builds run without check overhead by default. Failed assertions and checks throw `InvalidOperationException` in both C# and Burst; `TrecsException` is reserved for external data checks (snapshots, recordings, blobs), which run in every build. `TrecsDebugAssert` has been merged into `TrecsAssert` (`Throws` removed; use NUnit's `Assert.Catch`), and `TRECS_INTERNAL_CHECKS` has been removed.
- **Recording APIs promoted to `Trecs`.** `TrecsRecordingSession`, `TrecsRecordingSessionRegistry`, `TrecsRewindBuffer`, `GameStateMode`, `BundleRecorder`, `BundleReplayer`, `RecordingBundle`, `RecordingBundleSerializer`, `SnapshotSerializer`, and related settings/metadata types moved from `Trecs.Internal` to `Trecs`, while internal helpers were trimmed from `Trecs.Internal`.
- **Job profiling define renamed.** Generated per-worker job timing now uses `TRECS_IS_PROFILING` instead of `SVKJ_IS_PROFILING`.
- **Duplicate template components fail at build time.** Declaring the same component twice in a template now throws during `WorldBuilder.Build()` instead of when adding an entity.

### Added

- **Burst-compiled struct systems.** A `partial struct` system can run `Execute`, `OnReady`, `OnShutdown`, and frame event hooks in Burst: scheduling jobs, iterating queries and sets, adding/removing/tagging entities, reading and writing components (including globals), drawing from `Rng`, controlling system pause/enable state, allocating heap collections, and tracking external jobs. `TRECS133` rejects class-only constructs in struct systems.
- **Declarative entity callbacks (`[OnAdded]` / `[OnRemoved]`).** Applying `[OnAdded]` or `[OnRemoved]` to a `[ForEachEntity]` method registers it as an entity callback. Static methods compile with Burst when opted in; instance methods run in C#. Callbacks auto-register after `OnReady`, or manually via the generated `Register[Method]` returning an `EntityCallbackSubscription` (disposable from Burst) when `AutoRegister = false`. `TRECS132` validates callback signatures.
- **Frame event hooks.** `[OnSubmissionStarted]`, `[OnSubmissionCompleted]`, `[OnDeserializeStarted]`, `[OnDeserializeCompleted]`, `[OnFixedUpdateStarted]`, `[OnFixedUpdateCompleted]`, `[OnVariableUpdateStarted]`, `[OnVariableUpdateCompleted]`, and `[OnInputsApplied]` on parameterless instance methods register hooks automatically (or manually with `AutoRegister = false`). In a struct system, hooks preserve struct state and run in Burst. `TRECS135` validates hook signatures.
- **`[RunInBurst]` and `BurstByDefault`.** `[RunInBurst]` opts systems, `[WrapAsJob]` methods, static entity callbacks, and job structs into Burst (supporting `[BurstCompile]` options and `[RunInBurst(false)]` overrides). `[assembly: TrecsSourceGenSettings(BurstByDefault = true)]` opts an entire assembly in. `TRECS134` rejects `[BurstCompile]` on Trecs-invoked system methods and misplaced `[RunInBurst]`. `[BurstCompile]` on standalone static helper methods in a system compiles them as Burst direct calls.
- **Synchronous `Run` on planned jobs.** Planned jobs generate `Run(...)` overloads that wait for conflicting jobs and execute synchronously on the main thread (in Burst when opted in).
- **Component-scoped lookups.** `[FromWorld(MatchByComponents = true)]` on `ComponentLookupRead<T>` or `ComponentLookupWrite<T>` covers every group holding `T` without listing tags or passing a `TagSet` at schedule time. `TRECS085` rejects it on other field kinds or combined with `Tag` / `Tags`.
- **Job kicks.** `WorldAccessor.KickJobs()` flushes scheduled jobs to worker threads immediately. `World.SetJobKickInterval(seconds)` configures the runner's automatic kick interval (default 0.5 ms; negative values disable interval kicks).
- **`InterpolatedFixedElapsedTime`.** Exposes the blended fixed-timeline timestamp shown by the current presentation frame for timing presentation effects against fixed-step events. `InterpolationUtil.CalculatePercentThroughFixedFrame` runs in Burst and measures from the latest fixed state to preserve precision in long sessions.
- **Optional `ISystem.Execute()`.** Systems that only establish ordering or host callbacks/hooks can omit `Execute()`. The Hierarchy inspector hides the enable toggle for systems without `Execute()`.
- **Burst-compatible group queries and metadata.** `QueryBuilder.Groups()`, `QueryBuilder.Matches(GroupIndex)`, `WorldAccessor.GroupHasTag<T>`, `WorldAccessor.GroupHasComponent<T>`, `SparseQueryBuilder.WithComponents(ComponentTypeIdSet)` / `WithoutComponents(ComponentTypeIdSet)`, and `ExternalJobTracker.ReadsGlobal<T>` / `WritesGlobal<T>` all run in Burst.
- **Deferred iteration counts on every custom parallel job.** All custom parallel jobs (`public void Execute(int)`) automatically receive `ScheduleParallel` overloads taking a `NativeList<T>` length or an `int*` count.
- **Growable heap collections inside parallel jobs.** `TrecsListWrite<T>` and `TrecsDictionaryWrite<TKey, TValue>` can grow inside parallel jobs using per-thread detached blocks adopted into the heap at the next phase boundary. `TrecsListWrite<T>` also gains `Sort` and `foreach`.
- **Async snapshot preparation.** `SnapshotSerializer.BeginSaveSnapshot` (`PendingSnapshot`) and optional `IWorldStateSection.PrepareSerialize` / `IComponentArraySerializer<T>.PrepareSerialize` run snapshot copies and checksums in jobs overlapping the rest of the frame.

### Changed

- **Unified structural-change and callback rules.** Role and `[VariableUpdateOnly]` checks run identically in native code from both `WorldAccessor` and `ConcurrentWorld` (variable accessors can again remove and move entities of `[VariableUpdateOnly]` templates), and executing-accessor and set-iteration checks now run in Burst as well. All `World.Events` observers, declarative callbacks, and frame hooks share a single native priority-ordered callback registry.
- **Single native world clock.** Fixed and variable clocks, frame counters, and interpolation offsets live in native world state read by both `WorldAccessor` and `ConcurrentWorld` in C# and Burst, so held handles always reflect the current frame. `VariableElapsedTime` and `VariableFrame` are no longer reset on unpause, snapshot restore, or fast-forward; fast-forward and single-step count frames directly so they work at any time scale.
- **Lookups read the live component table.** `ComponentLookupRead<T>` and `ComponentLookupWrite<T>` share a live group-to-component table with no per-schedule gather, no `IDisposable` requirement, and `IndexOutOfRangeException` on out-of-bounds access.
- **Group jobs execute in parallel across `[FromWorld]` lookups.** `[ForEachEntity]` schedules now combine and track `[FromWorld]` lookup dependencies once across all matched groups instead of serializing group jobs on lookups. Cross-group targets in one schedule follow the same non-aliasing rules as intra-group targets, and external containers written across groups require `[NativeDisableContainerSafetyRestriction]`.
- **Heap snapshot and limit checks run in every build.** `NativeHeap` and `NativeSharedHeap` validate snapshot counts, slots, and page references and throw `TrecsException` on invalid data or exhausted side-table index space in all builds. Leak reports record the allocating accessor in Burst and C# (plus caller file/line in C# when checks are enabled).
- **Access recording, sync warnings, and profiler markers.** `IAccessRecorder` and `WorldSettings.WarnOnJobSyncPoints` now capture Burst struct systems and job plans. Trecs profiler markers always emit to the Unity Profiler. Generated glue types are stamped with `[EditorBrowsable(EditorBrowsableState.Never)]`.

### Performance

- **Burst job scheduling.** Planned jobs schedule directly from Burst with no managed-to-native transitions per schedule (measured on a 1,200-unit simulation in the Editor: 4.3 ms down to 2.6 ms per fixed step).
- **Static component query sets.** `WithComponents<T…>` and `WithoutComponents<T…>` read cached `ComponentTypeIdSet` instances instead of interning per call, matching tag-query cost.
- **Faster submission and interpolation.** Entity handle assignment and small-to-medium component removals (< 200,000 entity-component pairs) run in batched Burst jobs (spawning and removing 4,000 entities: add submission 3.8 ms to ~2.3 ms, remove submission 3.3 ms to ~1.8 ms). Previous interpolated values are saved via `MemCpy` rather than per-component jobs, and `SnapshotPayloadPool` reuses capture buffers with headroom.

### Fixed

- `WorldAccessor.TryComponent` no longer returns `true` for indices past the end of a group (such as removed entities).
- `ConcurrentWorld.TryGetEntityIndex` now returns `false` for recycled handle slots whose entity has not been submitted yet.
- Removing an entity from a C# remove callback no longer queues a duplicate removal during submission.
- Frames that exceed `MaxSecondsForFixedUpdatePerFrame` drop unsimulated time instead of adding it to `FixedElapsedTime`, preventing replay desyncs after frame hitches.
- `SystemRunner` now advances `FixedFrame` after completing fixed-phase jobs so running jobs cannot observe the next frame number mid-step, and stops the fixed-update loop immediately when paused mid-loop.
- Fixed key loss when `TrecsDictionaryWrite` grows and rehashes buckets.
- Fixed tracking and safety-handle release for jobs whose lookups match zero groups.
- Fixed domain-reload validation when Burst schedules an unregistered generic job type.
- Fixed source-generated interpolator systems missing execution wiring.

## [0.3.0] - 2026-10-17

### Added

- **World state sections.** `IWorldStateSection` and `World.AddStateSection` carry simulation state held outside components and heaps (a system's containers, a queue between systems) through snapshots, recordings, checksums and desync dumps.
- **Deferred iteration counts.** A custom job that declares `IJobParallelForDefer` gets `ScheduleParallel` overloads that take the count as a `NativeList` length or, in an assembly that allows unsafe code, an `int*`, with a required batch size. TRECS072 rejects `IJobParallelForDefer` on a `[ForEachEntity]` job.
- **Batch size override.** Every generated `ScheduleParallel` takes a trailing optional `innerloopBatchCount`. `0`, the default, keeps `JobsUtil.ChooseBatchSize`.
- **Burst AOT coverage in CI.** A standalone IL2CPP job runs the PlayMode tests under Burst AOT, with a regression test that reads `Tag<T>.Value` inside a Burst job (issue #10). In-editor Burst falls back to managed code on such a compile error; a player build fails.
- **Committed generator DLL checked in CI.** CI decompiles the committed `Trecs.SourceGen.dll` and a fresh build and fails when they differ. The DLL builds reproducibly: no debug block, no git SHA.
- **Frame counts in jobs.** `NativeWorldAccessor` gains `FixedFrame` and `Frame`. `Frame` follows `WorldAccessor.Frame`: a fixed or phase-less accessor gets the fixed frame.
- **Ordering on identity types.** `EntityHandle`, `TypeId`, `ComponentTypeId`, `Tag` and `BlobId` implement `IComparable<T>`, so they sort and can key sorted containers.

### Changed

- **Runtime rewind.** `TrecsRewindBuffer`, `TrecsRecordingSession`, `TrecsRecordingSessionRegistry` and `GameStateMode` moved from `Trecs.Editor` to the runtime assembly and are public (`Trecs.Internal`), so game code can record, scrub and replay a world outside the editor. A world's session is shared and built only through `TrecsRecordingSessionRegistry.Acquire`, which returns a lease; the session lives until every lease is disposed, so the Player window and game code drive one session and closing the window never disposes it under game code. A desync raises `TrecsRewindBuffer.Desynced`; the editor pauses play mode on it as before.
- **Desync dumps in every build.** `TrecsRewindBuffer.DumpDesyncDiff`, `FlatPathSerializationWriter` and the serialization scopes that name its paths are no longer `DEBUG`-only, so a release build can write the two states of a desync as flat-path text. Outside a dump, a scope costs one type check. The native heap is dumped one entry per allocation, named by slot and type; `DEBUG` builds name it by the allocating file and line instead.
- **Serialization format 3.** World state always carries its state-section block, even with no sections, so a snapshot and a world that disagree on their sections fail the load with a message that says so. Format 2 payloads still load; one holding world state loads only into a world without sections. `ISerializationReader` gains `FormatVersion`.
- **A loaded recording never goes live on its own.** At its tail, and on any step past it, it pauses (or loops), as a scrubbed auto-recording does. `ForkAtCurrentFrame` (Record in the Player window) is the only way to live capture. Before, resuming past the tail promoted the recording to live capture.

### Fixed

- A custom job whose only world-wired fields are `[FromSingleEntity]` or `[FromGlobalEntity]` gets its `Schedule`. Before, the generator emitted nothing and gave no diagnostic, so the job could not pick up the dependency on the singleton's writers.
- `Tag<T>.Value` is readable from Burst AOT code (issue #10). It was a mutable static, which Burst rejects with BC1040 in Standalone and IL2CPP builds.
- The `[FromGlobalEntity]` error for an unresolved `TrecsTags.Globals` is TRECS131. It shared TRECS119 with the `[NonCopyable]` by-value parameter rule, which keeps TRECS119.
- `SampleCycler` works in a project the samples were imported into: it no longer reads the build settings.
- `package.json` has the `license` and `repository` fields that UPM and OpenUPM need.
- Samples run without a graphics device: the simulation and its Burst jobs tick, only the draw submission is skipped.
- Sample and docs links: tutorial companion-doc slugs, sample 10 named Dynamic Collections everywhere.

## [0.2.0] - 2026-05-07

Large redesign pass covering package consolidation, accessor permissions, heap-backed collections, source-gen diagnostics, native pointer internals, and editor tooling. All breaking changes are mechanical text-level migrations unless otherwise noted.

### Added

- **Single-package layout.** `com.trecs.serialization` merged into `com.trecs.core` — the project is now a single UPM package.
- **Accessor roles.** New `AccessorRole` enum (`Fixed`, `Variable`, `Unrestricted`) replaces the previous `SystemPhase` / `IsEditor` parameters. The role drives component read/write rules, structural-change rules, and heap-allocation rules in one place.
- **Heap-backed collection types.** `TrecsList<T>`, `TrecsDictionary<TKey, TValue>`, and `TrecsArray<T>` — deterministic, serializable, heap-allocated collections that can live inside ECS components. Each has separate `Read`/`Write` wrappers with version-checked safety guards that hold in shipping builds.
- **`BlobBuilder` / `BlobArray<T>` / `BlobRef<T>`.** Build relocatable blob allocations (root struct + trailing arrays) that can be handed to `NativeSharedPtr.AllocTakingOwnership`.
- **Input pointer types.** `InputSharedPtr<T>`, `InputUniquePtr<T>`, `InputNativeSharedPtr<T>`, `InputNativeUniquePtr<T>` for frame-scoped input data that participates in the input recording pipeline.
- **`[NonCopyable]` / `[Copyable]` attributes.** Prevent accidental by-value copies of structs (including `IEntityComponent` by default). Source-gen diagnostics TRECS118–120.
- **`[Immutable]` attribute.** Enforces that types stored via `SharedPtr<T>` are immutable (readonly fields, no public setters). Source-gen diagnostics TRECS125–127.
- **Determinism analyzers.** TRECS128/129 flag `Dictionary`/`HashSet` iteration in fixed-update systems; TRECS130 flags non-deterministic APIs (`DateTime.Now`, `System.Random`, `UnityEngine.Random`, etc.) in fixed-update systems.
- **System-control APIs.** `WorldAccessor.SetSystemEnabled(int, EnableChannel, bool)` with multi-channel AND semantics, plus deterministic `WorldAccessor.SetSystemPaused` for replay-safe pauses. `IsSystemEffectivelyEnabled` query for debug UIs.
- **`WorldAccessor.StepFixedFrame`** for single-frame stepping outside the system runner.
- **Trecs Player editor window.** Record / playback / snapshot / scrub / fork / loop UI, with a Saves library for managing recordings and snapshots.
- **Hierarchy editor window.** Persisted expand/collapse, search, identity-based selection, per-entity component inspector with JSON edit.
- **`WorldRegistry`** — static registry of active `World` instances. `World.DebugName` / `WorldBuilder.SetDebugName(string)` for editor dropdowns.
- **`World.Events.OnShutdown()`** — fires during `World.Dispose()` after `RemoveAllEntities` but before infrastructure teardown.
- **Constructor-positional shorthand on tag attributes.** `[ForEachEntity]`, `[SingleEntity]`, and `[FromWorld]` accept tags as `params Type[]` — e.g. `[ForEachEntity(typeof(EcsTags.Enemy))]`.
- **`[SingleEntity]` is now per-parameter / per-field** and works in plain `Execute`, mixed with `[ForEachEntity]`, `[WrapAsJob]` auto-generated jobs, and hand-written job-struct fields.
- **`[GlobalIndex]` parameter attribute** on iteration `Execute` methods — receives the packed 0..N-1 index across all groups. Job-side only.
- **`[Serializable]` auto-emitted on `IEntityComponent` partials.**, for use with Hierarchy editor window to allow changing entities dynamically at runtime via unity inspector
- **Recording system rewritten as `RecordingBundle`.** New surface: `BundleRecorder`, `BundlePlayer`, `RecordingBundle`, `RecordingBundleSerializer`. A bundle is a single self-contained replayable session: initial snapshot + input queue + sparse desync checksums + auto-anchor snapshots + user snapshots.
- **`EntityHandle.TryToEntity(WorldAccessor)`** overload.
- **Source-gen diagnostics.** ~80 structured diagnostics (TRECS001–TRECS130) with dedicated tests.
- **New samples.** `10_DynamicCollections` (renamed from `10_Pointers`), `13_AspectInterfaces`, `14_BlobSeedPattern`, `15_ReactiveEvents`, `16_MultipleWorlds`, `17_HeightmapBlobs`. `11_Snake` moved from `com.trecs.serialization` into the core tutorials.

### Changed (breaking)

- **`com.trecs.serialization` merged into `com.trecs.core`.** The project is now a single package. Drop `com.trecs.serialization` from your `Packages/manifest.json`.
- **`HeapAccessor` removed as separate class**, folded into `WorldAccessor`. `world.Heap.AllocShared(...)` becomes `world.AllocShared(...)` directly.
- **`EntityAccessor` ref struct removed.** Operations moved to extension methods on `EntityHandle`/`EntityIndex` — e.g. `entity.Component<T>(world)`, `entity.SetTag<T>(world)`.
- **`NativeSharedPtr<T>` rearchitected.** Struct shrinks from 12B to 4B (chunked directory replaces hash-map resolver, enabling concurrent Burst-visible allocation). API: `DisposeHandle` → `DecrementRef`, `ptr.BlobId` → `ptr.GetBlobId(world)`.
- **`[ExecutesAfter]` / `[ExecutesBefore]` renamed to `[ExecuteAfter]` / `[ExecuteBefore]`.**
- **`[Phase(...)]` renamed to `[ExecuteIn(...)]`.**
- **`SetDef` renamed to `EntitySet`** (internal storage to `EntitySetStorage`).
- **Accessor creation API.** `World.CreateAccessor(string)` removed. Use `World.CreateAccessor(AccessorRole, string)`.
- **`[VariableUpdateOnly]` enforced symmetrically.** Writes blocked from non-`Fixed` phases; `[Constant]` writes blocked outside fixed-update. Support on entity sets removed (use templates).
- **`[FixedUpdateOnly]` attribute removed.** Fixed-update systems already have full write permission.
- **Aspect interfaces detected via `IAspect` marker** instead of `[AspectInterface]` attribute.
- **`ITemplate` field declarations must omit access modifiers** (TRECS034 reworked). Generator suppresses CS0169/CS0414/CS0649/IDE0051/IDE0052.
- **`IHasTags<...>` renamed to `ITagged<...>`.**
- **`IHasPartition<...>` replaced by `IPartitionedBy<...>`** with dimension-based semantics. Each declaration is one dimension; multiple declarations cross-product automatically. New arity-1 form `IPartitionedBy<T>` for presence/absence.
- **`MoveTo` removed; `SetTag<T>` / `UnsetTag<T>` are the only structural tag-change verbs.** Multiple calls on the same entity in one submission coalesce; same-dim conflicts throw.
- **`[ForEachEntity(..., Without = typeof(T))]`** queries the absent partition of a presence/absence dimension.
- **Native collection cleanup.** Sequence-shape collections standardize on signed-`int` `Length`. `IsEmpty()` → `IsEmpty` property. `NativeBuffer` collapses read/write pointer accessors into `GetRawPointer`.
- **`FixedArray2/16/128<T>` indexer is read-only.** Writes go through `arr.Mut(i) = value`.
- **`BlobPtr<T>` / `NativeBlobPtr<T>` moved to `Trecs.Internal`.** Use `SharedPtr<T>` / `NativeSharedPtr<T>` via `WorldAccessor`.
- **Heap auto-ID allocation removed.** Variable-update systems can no longer allocate persistent blobs.
- **`SerializationFlags` is now bit-flags** (`long` bitmask, values are powers of two).
- **Fast-forward API targets a frame**, not a time.
- **`SystemRunner.StepFrame` renamed `StepFixedFrame`.**
- **`ISystem.OnReady` runs in execute order** (Input → Fixed → EarlyPresentation → Presentation → LatePresentation), not registration order.
- **`ISystem.OnReady` runs after the global entity is submitted.** `OnAdded` subscriptions from `OnReady` won't fire for global-entity creation.
- **`IComponentAccessRecorder` renamed to `IAccessRecorder`.**
- **`EntityHandle.UniqueId` renamed to `Id`.**
- **`MissingInputBehavior` values shortened:** `ResetToDefault` → `Reset`, `RetainCurrent` → `Retain`.
- **"Bookmark" terminology replaced with "Snapshot"** throughout recording system.
- **Frame-event names made symmetric.** `OnSubmission` → `OnSubmissionCompleted`, `OnPostApplyInputs` → `OnInputsApplied`. New `OnVariableUpdateCompleted` event.
- **`QueryBuilder` method renames:** `Single` → `SingleHandle`, `EntityHandles` → `Handles`, `EntityIndices` → `Indices`.
- **`RemoveAllEntitiesOnDispose` setting removed** — entities are always removed on dispose.
- **`[SingleEntity]` is per-parameter / per-field.** The previous method-level form no longer compiles.
- **`PtrHandle` is now a `readonly struct`.**
- **`NativeArraySerializer<T>` / `NativeListSerializer<T>`** accept an `Allocator` constructor parameter (defaulting to `Persistent`).
- **`IEnumerable` removed from Trecs collection types** to prevent accidental boxing allocations.
- **`10_Pointers` sample renamed to `10_DynamicCollections`.**
- **`13_SaveGame` sample removed.**

### Changed

- **Source-gen polish.** Nested-class scope support, consolidated tag parsing, unified `[SingleEntity]` emit path, value-equatable pipeline models for effective incremental cache, `[GeneratedCode]` attribute stamped on all generated types.
- **System-effectively-enabled** display: hierarchy rows grayed when disabled.
- **Submission pipeline** optimized with Burst-jobified parallel fill, per-group staging bags, native component layout metadata.
- **NativeHeap serialization** optimized with struct blits and direct chunk walk.
- **`BinarySerializationReader`** refactored to operate on `ReadOnlyMemory<byte>` instead of `MemoryStream`.

### Removed

- `com.trecs.serialization` package (merged into `com.trecs.core`).
- `DenseDictionary<TKey,TValue>`, `DenseHashSet<T>`, `NativeDenseDictionary<TKey,TValue>` (replaced by `IterableDictionary` / `IterableHashSet` / `NativeIterableDictionary`).
- `FastList<T>`, `ReadOnlyFastList<T>`, `LocalReadOnlyFastList<T>`.
- `HeapAccessor` class (folded into `WorldAccessor`).
- `EntityAccessor` ref struct.
- `SimpleResizableBuffer<T>`.
- `[FixedUpdateOnly]` attribute.
- `[AspectInterface]` attribute and `AspectValidator.ValidateUsagePatterns`.
- `warnOnMissing` parameter on `[Input(...)]`.
- `RecordingHandler` / `PlaybackHandler` / `AutoRecordingSnapshot` / `PlaybackStartParams` / `RecordingMetadata` (replaced by `BundleRecorder` / `BundlePlayer` / `RecordingBundle`).
- `World.AllocShared` / `World.AllocUnique` (use `WorldAccessor` allocation methods).
- `NativeAllocTracker` (relies on Unity's built-in native-leak detection).
- Legacy `Group.cs` runtime type (`GroupIndex` is the canonical handle).
- `FixedTypeCommon.cs`.
- `SerializableByteArraySerializer` (replaced by `WriteBytes` / `ReadBytes`).
- `IStableHashProvider` (collapsed into `GetHashCode`).
- `SharedNativeInt`.
- Per-component R/W access badges from the entity inspector.
- Stale diagnostic descriptors: TRECS006, 010, 011, 014, 017, 018, 019, 021, plus reserved-but-never-shipped gaps.
- `AccessorRole.Bypass` / `AccessorRole.Input` (use `Unrestricted`; input permissions auto-derived from `[ExecuteIn(Input)]`).
- `World.CreateAccessor(string)` overload.
- `RemoveAllEntitiesOnDispose` setting.

## [0.1.0] - 2026-04-18

### Added

- Initial release
