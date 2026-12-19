# FAQ

## Can I use Trecs alongside Unity's built-in ECS (DOTS)?

Yes — they are completely independent. You can run both in the same project and synchronize Trecs with Unity ECS using an approach similar to [OOP Integration](oop-integration.md).

## Do I have to maintain determinism and serialization support to use Trecs?

No. Both are opt-in.

You can use `UnityEngine.Random`, `Time.deltaTime`, and store mutable state in system fields. The simulation will run fine. However, you should be aware of what you give up:

- **Record / replay / scrub** — the editor's rewind buffer and recording sessions rely on deterministic re-simulation. Non-deterministic systems make replays drift from the original run.
- **Snapshots** — save/load via the snapshot system requires that mutable simulation state live in serializable components, heap containers, or registered [`IWorldStateSection`](../experimental/serialization.md) implementations. Unregistered system fields are lost on restore.
- **Analyzer warnings** — the built-in analyzers (`TRECS128`–`130`) flag `Dictionary`/`HashSet` iteration (`TRECS128`), `NativeHashMap`/`NativeHashSet` iteration (`TRECS129`), and non-deterministic APIs (`UnityEngine.Random`, `Time.deltaTime`, `DateTime.Now`, `System.Random`, etc., `TRECS130`) inside fixed-update systems. Since fixed update is the default phase, most systems are checked. You can suppress them locally with `#pragma warning disable TRECS130` or project-wide via `.editorconfig` / `csc.rsp`, though re-enabling determinism later in a project is substantially harder than starting with it.
- **Testing** — deterministic simulations are straightforward to test headlessly (feed inputs, assert outcomes). Non-deterministic ones require tolerance ranges or mocking.

If you only need non-deterministic behavior outside simulation (rendering, audio, UI, input capture), put that logic in `EarlyPresentation`, `Input`, `Presentation`, or `LatePresentation` — the determinism analyzers only run in `Fixed`.

## What's the practical entity ceiling?

The included samples scale up to ~1M entities ([Sample 12 — Feeding Frenzy Benchmark](../samples/12-feeding-frenzy-benchmark.md) presets scale up to 1M fish; [Sample 05 — Job System](../samples/05-job-system.md) starts at 5,000 particles and scales up to 100k). Beyond that, rendering is usually the bottleneck rather than the ECS. Structure-of-arrays storage and contiguous iteration scale well past 100k with Burst-compiled jobs.

## What's the overhead of source generation?

All generators use Roslyn's `IIncrementalGenerator` API with value-equatable models (retaining no Roslyn symbols), so the pipeline short-circuits code emission whenever a model has not changed. Editing a file that does not affect any Trecs attribute typically costs zero generation work, and editing one that does only regenerates the affected outputs.

## Do I have to use `[WrapAsJob]` — can I still write manual jobs?

Yes. `[WrapAsJob]` is a convenience that wraps a static `[ForEachEntity]` method into a parallel job (Burst-compiled when opted in via `[RunInBurst]` or `BurstByDefault = true`). For patterns `[WrapAsJob]` does not cover — custom non-entity or deferred iteration counts, custom `QueryBuilder`s, runtime `TagSet` parameters, manual `JobHandle` chaining (`extraDeps`), custom `innerloopBatchCount`, or synchronous `.Run(World)` — declare a manual `partial struct` job (source generation adds `IWorldJob` or `IWorldJobFor` automatically) or register an external Unity job with `World.TrackExternalJob(handle)`. [Sample 05 — Job System](../samples/05-job-system.md) demonstrates both `[WrapAsJob]` and a manual job struct.

## Can I add or remove components from an entity at runtime?

No. Components are locked to the entity's template at creation. This is a deliberate design choice. Escape hatches:

- **[Partitions](../core/templates.md#partitions)** — declared moves between tag combinations of the same template; component data is preserved.
- **Boolean / enum fields on a component** — simplest for "in state X, ignore field Y", but unused fields still take memory in every state.
- **[Sets](../entity-management/sets.md)** — sparse membership flags, independent of component storage.
- **Child entity** — when the conditional shape needs *different* components, spawn a separate entity and reference it via an `EntityHandle` on a parent component.

## Where do I report bugs / request features?

[GitHub Issues](https://github.com/svermeulen/trecs/issues) for bugs and concrete feature requests. For open-ended questions, design discussion, or sharing what you're building, use [GitHub Discussions](https://github.com/svermeulen/trecs/discussions).
