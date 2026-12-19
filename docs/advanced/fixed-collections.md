# Fixed Collections

Components must be unmanaged structs, so a component field can't hold a `List<T>` or an array. For small bounded collections inside a component — equipment slots, active buffs, tracked targets — `Trecs.Collections` provides two size-specialized value types that store elements inline.

| Type | Shape | Use when |
|---|---|---|
| [`FixedArray2<T>`–`FixedArray256<T>`](#fixedarrayn) | Fixed length, every slot always live | Count equals capacity (no runtime length) |
| [`FixedList2<T>`–`FixedList256<T>`](#fixedlistn) | Fixed capacity, variable `Count` | Count varies per entity up to a known upper bound |

Both require `T : unmanaged`. Available power-of-two sizes are `2`, `4`, `8`, `16`, `32`, `64`, `128`, and `256` (bounds and capacity checks compile in when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled).

All fixed collections are marked `[NonCopyable]` because their data is stored inline — copying the struct duplicates the internal storage, and mutations on the copy silently leave the original unchanged. Pass them by `ref` or `in`, not by value. Any struct that contains a fixed-collection field is itself non-copyable (the rule propagates transitively). See [Copy semantics](../core/components.md#copy-semantics) for details.

## Read / write split

The indexer returns `ref readonly T` — read with `arr[i]`, but you can't write through it. Writes go through `.Mut(i)`, which returns `ref T`:

```csharp
ref readonly var x = ref arr[i];  // readonly ref (no copy, works through `in` too)
arr.Mut(i) = 5;                    // write (requires mutable reference to arr)
ref var r = ref arr.Mut(i);        // mutable ref for in-place updates
r += 1;
```

This makes `in FixedArrayN<T>` and `in FixedListN<T>` parameters safe: readers can index freely (no defensive copy, no hidden mutation), and writes fail to compile because `Mut` is a `this ref` extension that cannot be called through a readonly reference.

```csharp
void Foo(in FixedArray16<int> arr)
{
    int x = arr[0];      // OK
    arr.Mut(0) = 5;      // COMPILE ERROR: arr is readonly, can't call `Mut`
}
```

## `FixedArray2<T>`–`FixedArray256<T>` { #fixedarrayn }

A fixed-length array stored inline. `default(FixedArray8<float3>)` gives 8 zeroed slots; nothing to initialize.

```csharp
using Trecs.Collections;

public partial struct Waypoints : IEntityComponent
{
    public FixedArray8<float3> Points;
}

ref Waypoints wp = ref handle.Component<Waypoints>(world).Write;
wp.Points.Mut(0) = new float3(1, 0, 0);
ref readonly float3 p = ref wp.Points[2];   // ref readonly — no element copy
ref float3 m = ref wp.Points.Mut(3);         // mutable ref
m.x += 1.0f;
```

**Members:** `Length`, readonly indexer, `==` / `!=`.
**Extension:** `Mut(i)` → `ref T`.

## `FixedList2<T>`–`FixedList256<T>` { #fixedlistn }

Each `FixedListN<T>` wraps a `FixedArrayN<T>` (`Buffer`) plus a `Count` of live elements. `Capacity` is fixed at `N`; `Count` starts at `0` and grows with `Add` up to `Capacity` (and has a bounds-checked setter).

```csharp
public partial struct ContactPoints : IEntityComponent
{
    public FixedList16<EntityHandle> Contacts;
}

ref ContactPoints cp = ref handle.Component<ContactPoints>(world).Write;
cp.Contacts.Add(otherHandle);

// Remove-during-iterate: walk backwards to avoid index skips.
for (int i = cp.Contacts.Count - 1; i >= 0; i--)
{
    if (ShouldRemove(cp.Contacts[i]))
        cp.Contacts.RemoveAtSwapBack(i);
}
```

**Members:** `Count`, `Capacity`, `IsEmpty`, readonly indexer, `==` / `!=`.
**Extensions:** `Mut(i)`, `Add`, `Clear`, `RemoveAt`, `RemoveAtSwapBack`.

| Operation | Cost | Preserves order? |
|---|---|---|
| `Add(item)` | O(1) | — |
| `Clear()` | O(1) (just resets `Count`; does not zero the buffer) | — |
| `RemoveAt(i)` | O(N) (shifts trailing elements) | Yes |
| `RemoveAtSwapBack(i)` | O(1) (overwrites slot `i` with the last element) | No |
| `Mut(i) = x` | O(1) | — |

`==` and `GetHashCode()` inspect `Count` and live slots only — bytes past `Count` (left over from prior `Clear` / `RemoveAt` calls, or uninitialized) are ignored.

## Choosing a size

The type name determines the footprint. A `FixedArray256<float4x4>` is **16 KB** per entity regardless of usage. Pick the smallest power-of-two variant that covers your worst case — for up to 100 elements, use `FixedList128<T>`.

## When to use dynamic collections instead

- **The upper bound varies widely across entities, or most entities hold far fewer elements than the cap.** A mostly empty `FixedArray256<T>` wastes storage on every entity in the template. Use a [dynamic collection](../experimental/dynamic-collections.md) (`TrecsList<T>`, `TrecsArray<T>`, or `TrecsDictionary<TKey, TValue>`) so the component holds a 4-byte handle while elements live on the world's heap.

## Relation to Unity's `FixedList*Bytes`

Unity's `Unity.Collections` provides `FixedList32Bytes<T>` through `FixedList4096Bytes<T>`. Key differences:

| | Trecs | Unity `FixedList*Bytes` |
|---|---|---|
| Sizing axis | Element count (`FixedList16<T>` = 16 slots, always) | Total bytes (`FixedList64Bytes<T>` = `~62 / sizeof(T)` slots) |
| Element read | `ref readonly T` — zero-copy, including through `in` parameters | `T` by value — copies the element on every read; `.ElementAt(i)` returns `ref T` and cannot be called through `in` |
| Element write | `.Mut(i)` returns `ref T`; rejected through `in` (compile error) | `list[i] = x` setter; rejected through `in` (compile error) |
| API surface | Minimal: `Add`, `Clear`, `RemoveAt`, `RemoveAtSwapBack`, `Mut` | Extensive: `IndexOf`, `Contains`, `Sort`, `IEnumerable<T>`, cross-size equality |
| Count-less variant | `FixedArray2<T>`–`FixedArray256<T>` | None |

