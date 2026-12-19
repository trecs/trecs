# Glossary

Trecs uses several similar-sounding terms with distinct meanings. Each entry links to the page that covers it in depth.

## Identifying entities

| Term | What it is |
|---|---|
| **[Entity](core/entities.md)** | An identifier that groups components; it holds no data of its own. |
| **[EntityHandle](core/entities.md#entityhandle)** | A *stable* reference to an entity that survives structural changes. Primary user-facing identifier with `Component<T>(world)`, `TryComponent<T>(world, out ...)`, `Remove(world)`, `SetTag<T>(world)`, `UnsetTag<T>(world)`, and `AddInput<T>(world, value)`. `Remove`, `SetTag`, and `UnsetTag` take `in ConcurrentWorld` (with implicit conversion from `WorldAccessor`), so the same signature works in C#, Burst, and jobs. |
| **[EntityIndex](advanced/entity-index.md)** | (Advanced) A *transient* direct storage index (buffer position within a group), valid only within the current submission cycle. Exposes the same entity operations (except `Exists`) without the handle-to-index lookup. Prefer `EntityHandle` unless profiling identifies handle lookup as a bottleneck. |

## Classifying entities

| Term | What it is |
|---|---|
| **[Tag](core/tags.md)** | A zero-cost marker struct (`ITag`) that classifies entities. Used in template definitions and as a query filter. |
| **[TagSet](advanced/groups-and-tagsets.md#tagset)** | Stable identity for a tag combination — a 32-bit interned ID derived from the member `TypeId` values. Portable across runs and serializable. |
| **[Template](core/templates.md)** | Compile-time blueprint declaring an entity's tags, components, partitions, and inheritance. |
| **[Abstract template](core/templates.md#abstract-templates)** | A template marked with the C# `abstract` keyword. Usable as an `IExtends<>` base but cannot be passed to `WorldBuilder.AddTemplate`. |

## Where entities live in memory

| Term | What it is |
|---|---|
| **[Group](advanced/groups-and-tagsets.md#groups)** | The structure-of-arrays storage (one contiguous buffer per component type) holding all entities that share a unique tag combination. |
| **[GroupIndex](advanced/groups-and-tagsets.md#groupindex)** | `ushort` runtime handle for a group, valid only for one `World`'s lifetime. |
| **[Partition](core/templates.md#partitions)** | A group an entity *moves between* at runtime via `SetTag<T>()` / `UnsetTag<T>()`, for cache locality across entities sharing dynamic state. Partitions an entity moves between share the same template and component types. |
| **[Set](entity-management/sets.md)** | A dynamic membership flag on entities, independent of tags and groups. Iteration visits only members. Allows efficient sparse iteration across groups. |

## Bundling component access

| Term | What it is |
|---|---|
| **[Component](core/components.md)** | Unmanaged struct (`IEntityComponent`) holding per-entity data. |
| **[Aspect](data-access/aspects.md)** | A `partial struct` (`IAspect` + `IRead<>` / `IWrite<>`) bundling related component access into one reusable view. |
| **[Aspect interface](advanced/aspect-interfaces.md)** | A `partial interface` extending `IAspect`, for polymorphic helpers across multiple aspects sharing the same component shape. |

## Touching the world

| Term | What it is |
|---|---|
| **[World](core/world-setup.md)** | Container that owns all entities, components, and systems. Drives the per-frame update. |
| **[WorldAccessor](core/world-setup.md#worldaccessor)** | Main-thread `readonly struct` handle for a world (usable in C# and Burst; check `.IsCreated` instead of `!= null`). Carries an `AccessorRole` that determines which operations are permitted. |
| **[AccessorRole](advanced/accessor-roles.md)** | `Fixed` / `Variable` / `Unrestricted` — controls what an accessor can do. System-owned accessors get the right role from their phase. |
| **[ConcurrentWorld](performance/jobs-and-burst.md#concurrentworld)** | Thread-safe, Burst-compatible counterpart to `WorldAccessor` for use inside jobs. |

## Running logic

| Term | What it is |
|---|---|
| **[System](core/systems.md)** | Class or struct implementing `ISystem`. Its `Execute()`, if it has one, runs each frame. |
| **[Phase](core/systems.md#phase-diagram)** | One of `EarlyPresentation` / `Input` / `Fixed` / `Presentation` / `LatePresentation` — controls when a system runs and what role it gets. |
| **[`[ForEachEntity]`](core/systems.md#foreachentity)** | Marks a method for source-generated entity iteration. |
| **[`[WrapAsJob]`](performance/jobs-and-burst.md)** | Turns a `[ForEachEntity]` method into a parallel job, in Burst with `[RunInBurst]`. |
| **[`[FromWorld]`](advanced/advanced-jobs.md#fromworld-auto-wiring-job-fields)** | Auto-populates fields on a hand-written job struct. |

## Lifetime mechanics

| Term | What it is |
|---|---|
| **[`[RunInBurst]`](performance/jobs-and-burst.md#opting-into-burst)** | Opts a system, job struct, `[WrapAsJob]` method, or static entity callback into Burst compilation (`[RunInBurst(false)]` keeps it in C#). |
| **[`[OnAdded]` / `[OnRemoved]`](entity-management/entity-events.md)** | Marks a `[ForEachEntity]` method as a declarative entity callback (Burst-compiled when `static` and opted in). |
| **[Submission](entity-management/structural-changes.md)** | The point in the frame where queued structural operations are applied. Add, remove, and partition transitions are deferred until submission. |
| **[Heap](experimental/pointers.md)** | Storage for managed or unmanaged data outside component buffers, accessed via `ObjectRef<T>`, `BlobRef<T>`, `NativeHeapPtr<T>`, `NativeBlobRef<T>`, or dynamic collections (`TrecsList<T>`, `TrecsArray<T>`, `TrecsDictionary<TKey, TValue>`). |
| **[BlobId](experimental/shared-heap-data.md#pattern-b-look-up-by-stable-blobid)** | Stable 64-bit identifier for a shared heap blob, supplied explicitly when allocating on the shared heap. |

## Quick mental model

- **[Tags](core/tags.md)** describe an entity's identity.
- **[Groups](advanced/groups-and-tagsets.md#groups)** store entities with the same tag combination in contiguous component buffers.
- **[Partitions](core/templates.md#partitions)** are groups that double as runtime state (entities move between them for high cache locality).
- **[TagSets](advanced/groups-and-tagsets.md#tagset)** are portable handles naming a tag combination.
- **[Sets](entity-management/sets.md)** are ad-hoc subsets you maintain yourself.
- **[Aspects](data-access/aspects.md)** are reusable bundles of read/write component access.
- **[Templates](core/templates.md)** are the compile-time blueprint; **[tags](core/tags.md)** are how runtime code refers to entities.
