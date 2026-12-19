# Accessor Roles

Every `WorldAccessor` (and any `ConcurrentWorld` derived from it) carries an `AccessorRole` that controls which components it can read or write, whether it can make structural changes, whether it can mutate the heap, and which RNG stream it can draw from. The role is set at creation and never changes.

System-owned accessors derive their role from their `SystemPhase` (see [System-owned accessors](#system-owned-accessors-vs-standalone-accessors) below). Non-system code creates accessors via `world.CreateAccessor(AccessorRole)` and selects the role explicitly.

When safety checks are enabled (`ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG`), crossing a role boundary throws an immediate `InvalidOperationException` rather than producing a silent desync later.

## The three roles

- **`Fixed`** — owns the deterministic simulation. Reads and writes simulation state and mutates persistent heap data. Render-only state (`[VariableUpdateOnly]`) is off-limits. Default for `[ExecuteIn(SystemPhase.Fixed)]` systems (the implicit default for any `ISystem`).
- **`Variable`** — drives presentation. Reads simulation state and reads or writes `[VariableUpdateOnly]` render state, but cannot mutate simulation state or persistent heap data. Default for the presentation phases (`EarlyPresentation`, `Presentation`, `LatePresentation`) and for `Input`-phase systems (which gain `AddInput<T>` and `AllocInput` permissions — see [Input System](../core/input-system.md)).
- **`Unrestricted`** — escape hatch for non-system code (lifecycle hooks, event callbacks, networking, debug tooling, scripting bridges). Bypasses role restrictions (though `[Constant]` components remain immutable, and heap mutations are still blocked while a deferred snapshot copy is reading the heap).

## Capability matrix

| Capability | `Fixed` | `Variable` | `Unrestricted` |
|---|---|---|---|
| Read simulation component (non-[`[VariableUpdateOnly]`](#vuo-field-vs-vuo-template)) | Yes | Yes | Yes |
| Write simulation component (non-[`[VariableUpdateOnly]`](#vuo-field-vs-vuo-template)) | Yes | No | Yes |
| Read or write [`[VariableUpdateOnly]`](#vuo-field-vs-vuo-template) component | No | Yes | Yes |
| Query or observe [`[VariableUpdateOnly]`](#vuo-field-vs-vuo-template) template | No | Yes | Yes |
| Heap mutation (`Alloc`, `AllocTakingOwnership`, `GetOrAlloc`, `Write`, `Set`, `Clone`, `Acquire`, `Dispose`, `EnsureCapacity`) | Yes | No | Yes |
| Structural change (`AddEntity`, `Remove`, `SetTag`, `UnsetTag`) on a simulation template | Yes | No | Yes |
| Structural change on a [`[VariableUpdateOnly]`](#vuo-field-vs-vuo-template) template | No | Yes | Yes |
| Read set (`Set<T>().Read`) | Yes | Yes | Yes |
| Mutate set (`Set<T>().Write`, `DeferredAdd`/`Remove`/`Clear`) | Yes | No | Yes |
| `SetSystemPaused` | Yes | No | Yes |
| `SetSystemEnabled` | No | Yes | Yes |
| `World.Rng` (phase-aware) | Yes | Yes | No (use `FixedRng`/`VariableRng`) |
| `FixedRng` | Yes | No | Yes |
| `VariableRng` and variable clocks (`Variable*`, `InterpolatedFixedElapsedTime`) | No | Yes | Yes |

Note on heap thread scope: `Alloc`, `Dispose`, `EnsureCapacity`, `Clone`, `Acquire`, `GetOrAlloc`, `AllocTakingOwnership`, and `ObjectRef.Set` require a main-thread `WorldAccessor`, while native `Write` views (`NativeHeapPtr`, `TrecsList`, `TrecsArray`, `TrecsDictionary`) also work from `ConcurrentWorld` in jobs.

During a `Fixed` system's `Execute()`, only that executing system's own `WorldAccessor` may touch ECS state — calling through a separate standalone accessor throws `InvalidOperationException` when checks are enabled.

### Field-level vs template-level `[VariableUpdateOnly]` { #vuo-field-vs-vuo-template }

`[VariableUpdateOnly]` applies at two scopes that behave differently for structural changes:

- **`[VariableUpdateOnly]` on a component field** — only that component is render-only state (`Fixed` cannot read or write it; `Variable`, `Input`, and `Unrestricted` can). Entities of the template remain simulation state, so `Fixed` and `Unrestricted` add, remove, and move them between partitions.
- **`[VariableUpdateOnly]` on a template class** — the entire template is render-cadence state (cameras, view-only helpers). Structural permissions invert: `Fixed` is rejected while `Variable`, `Input`, and `Unrestricted` add, remove, and move them between partitions. These groups are excluded from determinism checksums.

See the [Components attribute reference](../core/components.md#component-field-attributes) for field-level usage.

## Picking a role for a standalone accessor

Non-system code (services, scene initializers, editor inspectors, tests) creates its own accessor via `world.CreateAccessor(AccessorRole role, string debugName = null)`:

- **`Fixed`** — deterministic simulation helpers, such as an `OnAdded`/`OnRemoved` observer that increments a global counter (see [Sample 15 — Reactive Events](../samples/15-reactive-events.md)).
- **`Variable`** — UI, camera controllers, and rendering managers that read simulation state and write render-only state.
- **`Unrestricted`** — scene initialization, debug menus, and editor tooling.

## System-owned accessors vs standalone accessors

System-owned accessors derive their role from `SystemPhase` automatically:

| `SystemPhase` | `AccessorRole` |
|---|---|
| `Fixed` | `Fixed` |
| `Input` / `EarlyPresentation` / `Presentation` / `LatePresentation` | `Variable` |

Presentation and input phases share the `Variable` role because they share read/write rules — only their [execution-order positions](../core/systems.md#phase-diagram) and `Input`'s `AddInput`/`AllocInput` permissions differ.

System code never calls `world.CreateAccessor(...)`; its role comes from `[ExecuteIn(...)]`. Use `CreateAccessor` only for standalone non-system code.

## Related

- [Shared Heap Data](../experimental/shared-heap-data.md) — the heap-specific subset of these rules, plus deterministic ID minting and the seeder / provider patterns for shared blobs.
- [Input System](../core/input-system.md) — how `[Input]` components and `AddInput<T>` work with input systems.
- [Time & RNG](time-and-rng.md) — `FixedRng` vs `VariableRng` deterministic streams.
- [Pausing & Disabling Systems](pausing-and-disabling-systems.md) — when to use `SetSystemPaused` vs `SetSystemEnabled`.
