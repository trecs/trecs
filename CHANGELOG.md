
# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- **Burst work in a system.** `[BurstCompile]` on a static method of a system that Trecs does not call makes it a Burst direct call.
- **`InterpolatedFixedElapsedTime`.** The point on the fixed timeline that the current frame shows, the time at which `Interpolated<T>` values are blended. For presentation timed from fixed-step events. `InterpolationUtil.CalculatePercentThroughFixedFrame` now reads its offset from the newest fixed state, so it stays exact in long sessions.
- **Job kicks.** `WorldAccessor.KickJobs()` starts the jobs scheduled so far on the workers at once. `World.SetJobKickInterval(seconds)` sets the main-thread time between the runner's own kicks (0.5 ms by default), and a negative value turns them off.
- **Lookups scoped by component.** `[FromWorld(MatchByComponents = true)]` on a `NativeComponentLookupRead/Write` reaches every group that holds the component, with no tags and no schedule-time `TagSet`. It resolves groups through the same cached path as a tagged lookup. TRECS085 rejects it on other field kinds and together with `Tag`/`Tags`.
- **Entity callbacks in Burst.** `[OnAdded]` and `[OnRemoved]` on a `[ForEachEntity]` method of a system make it a callback for the entities it matches. A static method runs in Burst and takes lookups, buffers and the `NativeWorldAccessor` as parameters, as a `[WrapAsJob]` method does. An instance method runs in C#. The system registers it after `OnReady`, or the generated `Register[Method]` does with `AutoRegister = false`. Burst code can call `Register[Method]` and dispose the `EntityCallbackSubscription` that it returns. Callbacks live in a native registry of the world, one list per group sorted by priority. `World.Events` observers of adds and removes are entries in the same lists, so all of them share one order.
- **Frame event hooks.** `[OnSubmissionStarted]`, `[OnSubmissionCompleted]`, `[OnDeserializeStarted]`, `[OnDeserializeCompleted]`, `[OnFixedUpdateStarted]`, `[OnFixedUpdateCompleted]`, `[OnVariableUpdateStarted]`, `[OnVariableUpdateCompleted]` and `[OnInputsApplied]` on a parameterless instance method of a system run it on that event. In a struct system it keeps the struct's state and runs in Burst where `Execute` does. The system registers it after `OnReady`, or the generated `Register[Method]()` does with `AutoRegister = false`, also from Burst. TRECS135 rejects a static, generic or non-void method and one with parameters.
- **Systems in Burst.** A system that is a `partial struct` has a `SystemWorld` as its `World`, and can run its `Execute`, `OnReady` and `OnShutdown` in Burst: it schedules jobs, counts queries, and reads and writes components of the global entity. TRECS133 rejects what only a class supports. A class works as before.
- **`SystemWorld` has every member of `WorldAccessor`.** Burst runs counts by tag, `GroupSlices`, and `TrackExternalJob` with reads and writes by tag, group or global. The other members reach the `WorldAccessor` and compile in C# only. `SystemQuery` also has `HasAnyCriteria` and the `ComponentTypeIdSet` terms, and `Groups` in C# only. In C#, a `SystemWorld` converts to a `WorldAccessor` and a `SystemQuery` to a `QueryBuilder`, until the world handles merge.
- **Entity operations in Burst on the main thread.** `EntityHandle.Exists`, `Remove`, `SetTag`, `UnsetTag` and `TryComponent`, and the same on `EntityIndex` without `Exists`, take a `SystemWorld`. `SystemWorld.TryComponent` reads or writes a component that an entity may lack.
- **World state in Burst on the main thread.** `SystemWorld` has `Rng`, `FixedRng` and `VariableRng`, `RemoveEntitiesWithTags`, `Set<T>()` and `Set(SetId)` with `Read`, `Write` and the deferred operations, and `SetSystemPaused`, `SetSystemEnabled` and their queries, all in Burst. `SystemQuery.InSet` iterates and counts the entities of a set. `SystemQuery.Matches(group)` says whether a group has the tags and components of the query, for Burst code that would ask `WorldInfo`. `Submit` stays in C#: it cannot run while systems execute.
- **Input arrays.** `InputNativeArrayPtr<T>` holds any number of unmanaged elements on an `[Input]` field, with the lifetime and rules of `InputNativeUniquePtr<T>`; TRECS123 rejects it in a `Retain` component. `InputNativeArrayPtr.Alloc` copies a span or a list, or gives a span to fill. `Read` returns a `ReadOnlySpan<T>`, empty for null. The input heap saves only the elements, in the existing format. `InputNativeUniquePtr<T>.Read` and `InputNativeArrayPtr<T>.Read` take a `SystemWorld`, in Burst on the main thread.
- **`[RunInBurst]`.** Chooses Burst for the code that Trecs generates an entry point for: on a system, its static entity callbacks, its `[WrapAsJob]` jobs and, in a struct, `Execute`, `OnReady` and `OnShutdown`; on a Trecs job struct, the job. On a method it overrides the system, and `[RunInBurst(false)]` keeps it in C#. It takes the options of `[BurstCompile]`. `[BurstCompile]` on a system type works the same; on a method of a system, TRECS134 rejects it, as it rejects `[RunInBurst]` on a method it cannot apply to.
- **`TrecsSourceGenSettings(BurstByDefault = true)`** puts all of the above in Burst unless it says `[RunInBurst(false)]`. A job struct that has its own `[BurstCompile]` keeps it.
- **`Run` on jobs.** Takes the arguments of the schedule call, and does the job at once on the main thread, in Burst.
- **Dynamic collections in callbacks.** `TrecsList` and `TrecsDictionary` allocate, dispose, read and write with a `NativeWorldAccessor` in an entity callback.
- **Dynamic collections and external jobs in struct systems.** `TrecsList`, `TrecsDictionary` and `TrecsArray` allocate, write and dispose with a `SystemWorld`. `SystemWorld.TrackExternalJob` returns a `SystemJobTracker`, which declares the global components the job reads and writes with `ReadsGlobal<T>` and `WritesGlobal<T>`.
- **Indirect iteration counts on every custom job.** Each custom parallel job has the `ScheduleParallel` overloads that take the count as a `NativeList` length or an `int*`.

### Changed

- **Breaking: one world handle.** The class `WorldAccessor` is gone. The struct `SystemWorld` took its name: `WorldAccessor` is the main-thread handle, in C# and in Burst, and its members that reach managed state compile in C# only. A null check is `IsCreated`. `NativeWorldAccessor` is `ConcurrentWorld`, the handle for any thread, and `ToNative()` is `ToConcurrent()`. A `WorldAccessor` converts to it implicitly, so an API that runs on any thread takes only `in ConcurrentWorld`: the `WorldAccessor` overloads of entity remove, tag, handle and index lookup, and of alloc, read, write and dispose on `TrecsList`, `TrecsArray`, `TrecsDictionary`, `NativeUniquePtr` and `NativeSharedPtr` are gone. Static entity callbacks take a `WorldAccessor`. Renames: `SystemQuery` to `QueryBuilder`, `SystemSetQuery` to `SparseQueryBuilder`, `SystemComponent` to `ComponentAccessor`, `SystemComponentBuffer` to `ComponentBufferAccessor`, `SystemJobTracker` to `ExternalJobTracker`; the access types lose `Native` (`ComponentRead`, `ComponentWrite`, `ComponentBufferRead`, `ComponentBufferWrite`, `ComponentLookupRead`, `ComponentLookupWrite`, `EntityHandleBuffer`, `EntityInitializer`, `AnonymousEntityInitializer`, `SetCommandBuffer`); `NativeSetRead` to `JobSetRead`, `NativeEntitySetIndices` to `JobSetIndices`, `NativeSetAccessor` to `DeferredSetAccessor`. Entries below name the types as they were then.
- **One structural-change rule.** Adds, removes and moves check the role and `[VariableUpdateOnly]` rule of the entity's group in native code, from any handle: a variable accessor can remove and move entities of a `[VariableUpdateOnly]` template again. A main-thread handle must also be the executing accessor during a fixed system's `Execute`.
- **`WorldAccessor.GroupHasTag<T>` and `GroupHasComponent<T>`** read the native group facts, in Burst.
- **No calls from Burst to C# in the scheduler.** Job types record their fields at load, and the world's group facts, column flags and type sets are native. Plans, queries and component columns are made in native code, which C# shares. A scheduling failure of the caller's code throws where it happens, with the details in the message, where checks compile in. `SystemWorld.ThrowIfFailed` is gone. Generated `AddFields` builds its own query with `plan.Query()`.
- **Breaking: checks compile in as in Unity Entities.** `TrecsAssert`, the scheduler's checks and the `#if` checks of Trecs compile in only where `ENABLE_UNITY_COLLECTIONS_CHECKS` (the editor) or `UNITY_DOTS_DEBUG` (opt-in for players) is defined, not where `DEBUG` is. A development build runs as lean as a release build. Burst drops the checks when its safety checks are off. `TrecsDebugAssert` is merged into `TrecsAssert`; its `Throws` is gone, use NUnit's `Assert.Catch`. The checks behind `TRECS_INTERNAL_CHECKS` and serialization memory tracking join them, and the define is gone. Checks of external data (snapshots, recordings, blob files) throw in every build.
- **Breaking: generated jobs read `TRECS_IS_PROFILING`.** The per-worker timing of jobs compiles in with `TRECS_IS_PROFILING`, as the rest of Trecs does, not `SVKJ_IS_PROFILING`.
- **Breaking: `Rng` is a struct.** `Rng`, `FixedRng` and `VariableRng` return the world's stream by `ref`. A copy draws its own stream, so `var rng = World.Rng` no longer advances the world's: write `ref var rng = ref World.Rng`. The constructor takes a seed; `new Rng()` is the all-zero state, which asserts on a draw.
- **Breaking: the set views hold a `SystemWorld`.** `SetAccessor`, `SetRead`, `SetWrite` and `SetByIdAccessor` are the same in C# and Burst. `WorldAccessor.Set` makes them from its `SystemWorld`.
- **System enable state is native.** The channel masks and pause bits are native arrays that `SystemWorld` reads and writes in Burst.
- **Breaking: a class system's `World` is a `SystemWorld`.** The generated main-thread overloads of `[ForEachEntity]` and `[FromSingleEntity]` methods, the constructors and `Query` of aspects, and the schedule methods of jobs that start in C# take a `SystemWorld`. A `WorldAccessor` converts to it.
- **Breaking: one view type per collection.** The managed `TrecsListRead`, `TrecsListWrite`, `TrecsDictionaryRead` and `TrecsDictionaryWrite` are gone. The native views took their names and work on every thread; `TrecsListWrite` gained `Sort` and `foreach`. A read view reaches its block through the heap on every access, as a write view does, so it sees a grow by a write view on the main thread. `Read` and `Write` no longer take a `WorldAccessor`: it converts to the `SystemWorld` overload.
- **Breaking: Burst is opt-in for systems.** Without `[RunInBurst]`, `[BurstCompile]` on the type or `BurstByDefault`, a system and its generated jobs run in C#.
- **Jobs start from Burst.** The first schedule of a job type by an accessor makes a plan: which fields to fill from where. One Burst call then does each schedule: dependencies, fields, the start of the job for each group, and tracking. Jobs with sets or with aspects of a single entity still do this in C#. Measured on a battle of 1,200 units in the editor with Debug code: 4.3 ms before and 2.6 ms after per fixed step.
- **Lookups read the live component table.** A lookup is a table from group to component, shared by all its schedules. Nothing is gathered or refreshed before a schedule, and access costs the same for any number of groups. `NativeComponentLookupRead/Write` and `NativeFactory` are no longer `IDisposable`. An index past the end throws `IndexOutOfRangeException`.
- **Breaking: own job interfaces.** Source generation adds `IWorldJob` or `IWorldJobFor` to a job, not `IJob` or `IJobFor`. So Unity's `Schedule` and `Run` extension methods no longer apply to a Trecs job. The generated methods take a `SystemWorld` or a `SystemQuery`, which a `WorldAccessor` and a `QueryBuilder` convert to. `IJobParallelForDefer` has no effect on one, and TRECS072 is gone.
- **Breaking: a duplicate component in a template throws when the world is built**, not when an entity is added.
- **`VariableElapsedTime` and `VariableFrame` are never reset.** Unpausing fixed update, restoring a snapshot and fast-forwarding no longer move them. Before, they jumped to the fixed time and to frame 0.
- **Fast-forward and single step count frames.** They no longer move variable time to make room for the steps, so a fast-forward reaches its target at any time scale.
- **Component queries cost the same as tag queries.** `QueryBuilder.WithComponents<T…>` and `WithoutComponents<T…>` read the static `ComponentTypeIdSet<T…>.Value` instead of interning a set on each call. `[ForEachEntity(MatchByComponents = true)]` passes its components four per call. Measured in the editor: 1136 ns before, 914 ns after, against 915 ns for `WithTags<T>`.
- **The group jobs of one schedule do not wait for each other on lookups.** A `[ForEachEntity]` schedule runs one Unity job per group. It now includes the dependencies of each `[FromWorld]` lookup once, before the group loop, and tracks each lookup once, after it, under all group jobs. Before, a job that wrote through a lookup ran its groups one after another, and so did a job that read through a lookup what it wrote by iteration. The rules inside one group now hold across groups: two entities of one schedule must not write the same target, and an entity must not read through a lookup what another entity of the same schedule writes. A container that such a job writes outside Trecs now needs `[NativeDisableContainerSafetyRestriction]`, because the group jobs write it at the same time. Iterated components, single-entity fields, `NativeFactory` fields and set command buffers keep their dependencies per group.

- **All `World.Events` share the native callback registry.** Frame events, entity adds, removes and moves, hooks and Burst callbacks are entries of one registry, one channel per event or per group and event, sorted by priority. A handler can subscribe to another event while it runs; subscribing to the running event asserts, as before.
- **One clock per world.** The fixed and variable time, the frames and the interpolation offset live in the world's native data, which the runner writes. `SystemWorld` and `NativeWorldAccessor` read the clock of their phase from there, in Burst and in C# alike. A held handle reads the current time; `ToNative()` no longer takes a copy. `SystemWorld.FixedDeltaTime`, `FixedElapsedTime`, `VariableDeltaTime`, `VariableElapsedTime`, `VariableFrame`, `InterpolatedFixedElapsedTime`, `GlobalEntityIndex` and `GlobalEntityHandle`, and `InterpolationUtil.CalculatePercentThroughFixedFrame`, run in Burst.
- **`SystemWorld.ComponentBuffer<T>` runs in Burst.** It returns a `SystemComponentBuffer<T>`, whose `Read` and `Write` wait for the jobs that use the component in the group, as those of `ComponentBufferAccessor<T>` do.
- **Breaking: callers take a `SystemWorld`.** `World.CreateAccessor` returns one. A world parameter of a `[ForEachEntity]` method, or of a method with `[FromSingleEntity]` parameters, is a `SystemWorld`; a `WorldAccessor` parameter is no longer recognized (TRECS005 for `[ForEachEntity]`). The range overload of a `[ForEachEntity]` method, the handlers of `EntityEventsBuilder.OnAdded`, `OnRemoved` and `OnMoved`, the heap pointers, `BlobBuilder.Build`, `AddInput` and `TrecsList`/`TrecsDictionary.EnsureCapacity` take a `SystemWorld`. The `WorldAccessor` overloads that had a `SystemWorld` twin are gone. In C#, a `SystemSetQuery` converts to a `SparseQueryBuilder`.
- **The rules of the executing accessor and of set iteration hold in Burst.** During a fixed system's `Execute`, component access through another accessor's `SystemWorld` throws, and so does a change to a set while a `SystemQuery.InSet` loop iterates the same group of it. Before, only `WorldAccessor` checked them.
- **Breaking: a failed check throws `InvalidOperationException` in C# as in Burst.** Burst turns any exception type that is not a .NET base class into `InvalidOperationException`, so `TrecsAssert` and the checks that Burst code reaches now throw it in C# too. A `TrecsAssert` message is empty in Burst, because Burst reads no `string` parameter, so the checks that Burst code reaches are `[Conditional]` check methods with a literal message, as in Unity Collections. Their message is the same in C# and in Burst, except that Burst writes a struct or an enum argument as the name of its type. `TrecsException` stays for checks of external data.
- **Breaking: `SystemWorld.AddEntity` runs in Burst.** It takes the native add of `NativeWorldAccessor`, gives the handle at once and returns a `NativeEntityInitializer`. The role rules of `WorldAccessor.AddEntity` hold, `[VariableUpdateOnly]` templates included. Submit checks that each component without a default got a value, for native adds as for those of `WorldAccessor`. `SystemWorld.CountEntitiesInGroup` and `CountAllEntities` run in Burst.
- **The access recorder sees struct systems, Burst code and jobs.** A component access is recorded the first time a world finds its column, on the main thread or for a job's plan, in native code. `World` hands the log to the `IAccessRecorder` after `Tick` and `LateTick`. A recorder set later gets the whole log.
- **`WarnOnJobSyncPoints` covers `SystemWorld`.** A main-thread access that completes a job logs the same warning from `SystemWorld`, in Burst, as from `WorldAccessor`.
- **The heap's leak report names the accessor.** Each allocation through a `SystemWorld` or `NativeWorldAccessor` records its accessor, in Burst too. In C#, the `SystemWorld` overloads of `TrecsList`, `TrecsDictionary`, `TrecsArray` and `NativeUniquePtr.Alloc` also record the caller's file and line; Burst code has no file. `NativeUniquePtr.Alloc` and `Dispose` with a `SystemWorld` run in Burst.
- **Heap snapshots and heap limits are checked in every build.** `NativeHeap` and `NativeSharedHeap` check the counts, slot indices and page references of a snapshot before they use them, and throw `TrecsException` for a value out of range, instead of a write out of bounds. A heap that uses up its side-table index space throws in every build. The heap no longer checks that the allocator returned memory, as in Unity Collections.
- **A job type index from before a domain reload fails a check** when Burst code schedules a generic job type that was not registered at load, instead of naming another type.
- **Faster adds and removes in submission.** Entity handles of an add are set in Burst. The removal of components runs in one Burst job below 200,000 entity × component pairs, instead of one parallel job per component. The editor's access recorder is called once per run of accessor and group, not per entity. Measured in the editor, Release code, 500 soldiers (4,000 entities) of Delve: add submission 3.8 ms before and about 2.3 ms after, remove submission 3.3 ms before and about 1.8 ms after.

### Fixed

- **`SystemWorld.TryComponent` returned true past the end of the group**, for example for an index whose entity was removed.
- **A remove in a C# entity callback no longer breaks the submission.** In a C# callback, `EntityHandle.Exists` with a `SystemWorld` saw an entity in its own remove callback as live, so a callback that removed it again queued a row that was gone. Every `NativeWorldAccessor` now knows the removed rows, as the Burst callbacks did.
- **A frame that falls behind no longer desyncs replays.** When fixed update exceeded `MaxSecondsForFixedUpdatePerFrame`, the runner added the time it had not run to `FixedElapsedTime`. That value goes into snapshots and checksums, so a recording made during a hitch failed its replay with no other difference. The frame now drops that time instead.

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
