# Best Practices

Recommended practices for building with Trecs.

## Systems

- **Declare system dependencies explicitly.** Use [`[ExecuteAfter]` / `[ExecuteBefore]`](../core/systems.md#system-ordering) instead of relying on registration order.
- **Pick the right [phase](../core/systems.md#update-phases).** `Fixed` for simulation, `Input` for queueing inputs, `EarlyPresentation` / `Presentation` / `LatePresentation` for rendering and transform sync. The phase determines which [Accessor Role](../advanced/accessor-roles.md) you get and what you're allowed to do in it.
- **Keep fixed-update objects stateless.** This includes systems and helper classes used by fixed-update systems. Constructor parameters with immutable configuration are fine. Mutable simulation state belongs in components, [heap pointers](../experimental/pointers.md), [dynamic collections](../experimental/dynamic-collections.md), or a registered [`IWorldStateSection`](../experimental/serialization.md) so it is serialized, deterministic, and visible to tooling. Otherwise state diverges between record and replay. Variable-update systems do not have this constraint, though components are still convenient for co-locating data with entities.
- **Opt into Burst intentionally.** Systems, `[WrapAsJob]` jobs, and static entity callbacks run in C# by default; add `[RunInBurst]` or `[assembly: TrecsSourceGenSettings(BurstByDefault = true)]` where you want Burst compilation.

## Components

- **Data only, no logic.** Components are unmanaged structs with fields. Put logic in systems.
- **Keep components small and focused.** Prefer `Health { Current, Max }` over a 20-field `CharacterStats`. Many components hold a single field — use [`[Unwrap]`](../core/components.md#the-unwrap-shorthand) with aspects to skip the outer struct.
- **Unmanaged only.** No reference types (classes, strings, or managed arrays). Use [`FixedList2<T>`–`FixedList256<T>`](../advanced/fixed-collections.md) for bounded inline lists, [dynamic collections](../experimental/dynamic-collections.md) (`TrecsList<T>`, `TrecsArray<T>`, `TrecsDictionary<TKey, TValue>`) for heap-backed unmanaged collections, and [heap pointers](../experimental/pointers.md) (`ObjectRef<T>`, `BlobRef<T>`, `NativeHeapPtr<T>`, `NativeBlobRef<T>`) for managed or shared heap data.

## Entities & Templates

- **Templates describe design concepts.** `Bullet`, `Player`, `Enemy` — not `EntityWithHealthAndPosition`.

## General

- **Prefer `World.Rng`, not `UnityEngine.Random`.** External RNG breaks replay. `FixedRng` and `VariableRng` are independent streams. Because `Rng` is a struct returned by `ref`, write `ref var rng = ref World.Rng;` when making multiple draws.
- **Prefer `World.DeltaTime` / `World.ElapsedTime`,** not `UnityEngine.Time.deltaTime`, `UnityEngine.Time.time`, `DateTime`, or `Stopwatch`.

## See also

- [Gotchas](gotchas.md) — common mistakes, edge cases, and surprises with the symptom / cause / fix for each.
