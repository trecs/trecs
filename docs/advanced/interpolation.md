# Interpolation

Simulation runs at a fixed timestep (default 1/60s); rendering runs at the variable frame rate. Interpolation smooths component values between fixed frames to prevent visual stuttering.

## How it works

The four steps below map onto the [per-frame phase order](../core/systems.md#phase-diagram):

1. **Before each fixed step (after `Input`, before `ApplyInputs` and `Fixed`):** the previous component values are copied into `InterpolatedPrevious<T>` via a fast `MemCpy` on the main thread.
2. **During fixed update:** systems update the component normally.
3. **During presentation:** `Interpolated<T>` is computed by blending previous and current values based on `InterpolationUtil.CalculatePercentThroughFixedFrame(World)` (Burst-compatible; clamped at `0.999` so it never extrapolates).
4. **Rendering:** read `Interpolated<T>` for smooth visuals, and use [`World.InterpolatedFixedElapsedTime`](time-and-rng.md#three-clocks) for presentation timers that need to stay aligned with interpolated motion.

## Setup

### 1. Mark fields as interpolated

In your template, use the `[Interpolated]` attribute:

```csharp
public partial class SmoothEntity : ITemplate, ITagged<MyTags.Smooth>
{
    [Interpolated]
    Position Position = default;

    [Interpolated]
    Rotation Rotation = default;

    OrbitParams OrbitParams;
}
```

Each interpolated field generates three components: `Position`, `Interpolated<Position>` (automatically `[VariableUpdateOnly]` with a default), and `InterpolatedPrevious<Position>` (simulation state inheriting the field's default). `[Interpolated]` can be combined with `[Input]`, but not with `[Constant]` or `[VariableUpdateOnly]`.

### 2. Define interpolation functions

Write static methods with `[GenerateInterpolatorSystem]` defining how each component type blends. The source generator creates a `Presentation`-phase system (`[ExecutePriority(-1000)]`, running before default-priority presentation systems) with a nested `[BurstCompile]` job for each, so your static method is automatically compiled into the Burst job:

```csharp
public static class MyInterpolators
{
    const string GroupName = "MyGameInterpolators";

    [GenerateInterpolatorSystem("PositionInterpolatedUpdater", GroupName)]
    public static void InterpolatePosition(
        in Position a, in Position b, ref Position result, float t)
    {
        result.Value = math.lerp(a.Value, b.Value, t);
    }

    [GenerateInterpolatorSystem("RotationInterpolatedUpdater", GroupName)]
    public static void InterpolateRotation(
        in Rotation a, in Rotation b, ref Rotation result, float t)
    {
        // nlerp is cheaper than slerp and sufficient for small angular deltas
        result.Value = math.nlerp(a.Value, b.Value, t);
    }
}
```

`GroupName` groups related interpolators so they can be registered together.

### 3. Register with WorldBuilder

The source generator creates `Add{GroupName}`, registering all interpolators in the group — both the previous-frame savers and the variable-update blending systems:

```csharp
var world = new WorldBuilder()
    .AddTemplate(SmoothEntity.Template)
    .AddMyGameInterpolators()  // Generated
    .Build();
```

### 4. Create entities with interpolated values

`SetInterpolated()` initializes all three components (current, interpolated, previous) in sync:

```csharp
world.AddEntity<MyTags.Smooth>()
    .SetInterpolated(new Position(startPos))
    .SetInterpolated(new Rotation(startRot))
    .Set(new OrbitParams { ... });
```

### 5. Read interpolated values for rendering

In a variable-update rendering system, read `Interpolated<T>` instead of the raw component:

```csharp
[ExecuteIn(SystemPhase.Presentation)]
public partial class RenderSystem : ISystem
{
    [ForEachEntity(typeof(MyTags.Smooth))]
    void Execute(in Interpolated<Position> pos, in Interpolated<Rotation> rot, in GameObjectId id)
    {
        var go = _goManager.Resolve(id);
        go.transform.position = (Vector3)pos.Value.Value;
        go.transform.rotation = rot.Value.Value;
    }
}
```

## What gets generated

For each `[GenerateInterpolatorSystem]` method, the source generator produces:

- An **`ISystem` with a nested Burst-compiled job** running in `Presentation` (`[ExecutePriority(-1000)]`), blending previous and current values via your function.
- An **extension method on `WorldBuilder`** (one per group) registering all `InterpolatedPreviousSaver<T>` instances and interpolator systems in the group.

You write the blend math; Trecs handles scheduling, dependency tracking, and registration.

## Best practices

- **Only interpolate visual components** — positions, rotations, scales, colors. Do not interpolate gameplay state such as health or ammo.
- **Use `SetInterpolated()` at creation** (on `EntityInitializer`) — keeps all three components in sync and avoids a first-frame jump. If you forget and the component has no default, Trecs throws at submission.
- **Group interpolators by project** — share a `GroupName` constant so one `Add{GroupName}()` registers everything.
- **Prefer `nlerp` over `slerp` for rotations** — angular deltas between fixed frames are small enough that the difference is imperceptible, and `nlerp` is much cheaper.

## See also

- [Sample 09 — Interpolation](../samples/09-interpolation.md): a full interpolation setup with custom blend functions.
