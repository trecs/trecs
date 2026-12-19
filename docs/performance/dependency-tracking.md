# Dependency Tracking

Trecs tracks which jobs read and write each component and inserts the required `JobHandle` dependency chain for you. Normally you do not need to call `JobHandle.CombineDependencies` or pass `JobHandle` values manually — Trecs schedules each job based on the `Read` and `Write` access it declares.

## Why this exists

Unity's job system makes dependency wiring your responsibility: every job needs the right input handle. Get it wrong and you get race conditions, or jobs running in sequence when they could run in parallel. Trecs inspects your access pattern (`in`/`ref` modifiers and the job access field types listed in the [thread-safety cheat sheet](../advanced/advanced-jobs.md#thread-safety-cheat-sheet)) and wires dependencies automatically at schedule time.

## The reader/writer model

Each piece of data follows a standard reader/writer rule:

- **Multiple readers** run in parallel.
- **A writer is exclusive** — it waits for all current readers and the previous writer to finish before starting.

Granularity is **per (component type, group)**. A job writing `Position` for `Fish` entities does *not* block a job reading `Position` for `Player` entities — different groups. (See [Groups & TagSets](../advanced/groups-and-tagsets.md).)

| Job A | Job B | Run in parallel? |
|-------|-------|---|
| Reads `Position` (Fish) | Reads `Position` (Fish) | Yes |
| Reads `Position` (Fish) | Writes `Position` (Player) | Yes — different group |
| Reads `Position` (Fish) | Writes `Position` (Fish) | No — writer waits |
| Writes `Position` (Fish) | Writes `Position` (Fish) | No — writer waits |

Same rule for [sets](../entity-management/sets.md): `JobSetRead` / `SetCommandBuffer` are tracked per (set type, group), just like components. Note that deferred set ops on `WorldAccessor` / `ConcurrentWorld` don't need to synchronize — they apply at submission, after all outstanding jobs complete.

## How dependencies get declared

The source generator inspects each job:

- Iteration parameters: `in T` reads `T`, `ref T` writes `T`.
- Job fields and parameters: the type encodes intent (`ComponentBufferRead<T>` vs `ComponentBufferWrite<T>`, `ComponentLookupRead<T>` vs `ComponentLookupWrite<T>`, etc.).

The generated `Schedule` and `ScheduleParallel` methods:

1. Combine the `JobHandle`s of every outstanding conflicting job and pass the result as the new job's input dependency — the new job waits, while the main thread continues without blocking.
2. Register the new job so subsequent schedules depend on it.

For `[ForEachEntity]` schedules with `[FromWorld]` lookups, lookup dependencies are combined once before the per-group dispatch loop and tracked once afterward under all group jobs, so group jobs run concurrently rather than serializing on lookups (see [Parallel group execution with lookups](../advanced/advanced-jobs.md#parallel-group-execution-with-lookups)). For external Unity jobs scheduled manually, register them with [`WorldAccessor.TrackExternalJob`](../advanced/advanced-jobs.md#external-job-tracking).

## Main-thread sync

Main-thread access through `WorldAccessor` (`handle.Component<T>(world)`, `ComponentBuffer<T>(group)`, `Set<T>()`, and `Run(...)` on planned jobs) lazily completes only the conflicting jobs:

- **`.Read`** — completes outstanding writers (readers keep running).
- **`.Write`** — completes outstanding writers **and** readers.

```csharp
// Completes jobs currently writing Position for this group;
// jobs that only read Position keep running.
ref readonly var pos = ref handle.Component<Position>(world).Read;

// Completes jobs reading OR writing Position for this group.
ref var posMut = ref handle.Component<Position>(world).Write;
```

That lazy sync is why you rarely call `JobHandle.Complete()` yourself — touching the data is the sync point.

!!! tip
    Main-thread access mid-phase forces conflicting in-flight jobs to complete, blocking the main thread until they finish. Enable `WorldSettings.WarnOnJobSyncPoints = true` to log warnings whenever a main-thread access (in C# or Burst) stalls on an in-flight job, and push hot work into jobs or later in the frame.

## Phase boundaries

Jobs synchronize across [update phases](../core/systems.md#phase-diagram):

- Every fixed-update step (`Input` and `Fixed`), `Presentation` (end of `Tick()`), and `LatePresentation` (end of `LateTick()`) ends with a full job fence, so fixed-phase jobs always complete before presentation runs.
- `EarlyPresentation` synchronizes before the first fixed step when one or more fixed steps execute that frame; when zero fixed steps run (or fixed update is paused), `EarlyPresentation` flows straight into `Presentation` under the dependency tracker until the end-of-`Tick()` fence.
- Within a phase, mix job and main-thread systems freely — the tracker orders them automatically. For manual worker-thread flushes, see [Job kicks](../advanced/advanced-jobs.md#controlling-when-scheduled-jobs-start-job-kicks).

## Summary

| Mechanism | When | What it does |
|---|---|---|
| Generated `Schedule` / `ScheduleParallel` | Job scheduling | Chains the new job's `JobHandle` behind conflicting jobs (no main-thread wait) and registers its access |
| Generated `Run` | Synchronous job execution | Completes conflicting jobs and executes immediately on the main thread |
| `.Read` | Main-thread component, buffer, or set access | Completes outstanding writers |
| `.Write` | Main-thread component, buffer, or set access | Completes outstanding writers and readers |
| Phase fence | End of `Input`/`Fixed` step, `Tick()`, and `LateTick()` | Completes all outstanding jobs |
