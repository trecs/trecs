# EntityIndex

`EntityIndex` is a transient counterpart to `EntityHandle` identifying an entity by its `(Index, GroupIndex)` position within a group's component buffers (`EntityIndex.Null` / `IsNull` represent no entity). It is valid only until the next submission — any add, remove, or partition move touching that group can shift buffer positions and invalidate the index.

In exchange, `EntityIndex` skips the handle-to-index lookup that `EntityHandle` performs internally. Because that lookup is already a single flat array index, `EntityIndex` saves very little while introducing an invalidation hazard.

**Prefer `EntityHandle` in almost all cases.** Use `EntityIndex` only when profiling shows handle resolution inside a hot inner loop — or when indexing directly into `ComponentLookupRead<T>` / `ComponentLookupWrite<T>` in jobs.

`EntityIndex` mirrors the entity-targeted operations on `EntityHandle` (except `Exists`, which only exists on `EntityHandle`):

```csharp
// Inside a system, `World` is the system's WorldAccessor.
EntityIndex idx = handle.ToIndex(World);       // or handle.TryToIndex(World, out var idx)
idx.SetTag<BallTags.Resting>(World);
idx.Component<Position>(World).Write = newPos; // or World.Component<Position>(idx).Write
```

- **Any thread (`in ConcurrentWorld`, with implicit conversion from `WorldAccessor`):** `Remove`, `SetTag<T>`, `UnsetTag<T>`, and `ToHandle`.
- **Main thread only (`WorldAccessor`):** `Component<T>`, `TryComponent<T>`, and `AddInput<T>`.

To convert back to a stable handle before crossing a submission boundary:

```csharp
EntityHandle h = idx.ToHandle(World);
```
