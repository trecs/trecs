# Time & RNG

Trecs provides phase-aware time and deterministic random number generation.

## Time properties

Access time values via the `World` accessor (one native world clock is shared across C# and Burst, so held `WorldAccessor` and `ConcurrentWorld` handles always reflect the current frame):

| Property | Description |
|----------|-------------|
| `DeltaTime` | Time step for the current phase (`0` outside system execution) |
| `FixedDeltaTime` | Fixed timestep (default 1/60 s) |
| `VariableDeltaTime` | Actual frame delta time (`Variable` / `Unrestricted` roles only) |
| `ElapsedTime` | Total elapsed time for the current phase (`0` outside system execution) |
| `FixedElapsedTime` | Total fixed-update time; advances only by fixed steps |
| `VariableElapsedTime` | Total variable-update time; never reset (`Variable` / `Unrestricted` roles only) |
| `InterpolatedFixedElapsedTime` | Point on the fixed timeline shown by the current frame (`Variable` / `Unrestricted` roles only) |
| `Frame` | Frame counter for the current phase (`FixedFrame` outside system execution) |
| `FixedFrame` | Fixed-update frame counter |
| `VariableFrame` | Variable-update frame counter; never reset (`Variable` / `Unrestricted` roles only) |

### Three clocks

- **`FixedElapsedTime`** is simulation state. It is saved in snapshots and checksums, and advances only when a fixed step runs. Use it in fixed-update systems.
- **`VariableElapsedTime`** is the presentation clock: the sum of `VariableDeltaTime`, scaled by the runner's `TimeScale` and Unity's `Time.timeScale`. Pausing fixed update, restoring a snapshot, or fast-forwarding never resets it. Use it for effects independent of simulation time (shader animations, idle motion, UI pulses).
- **`InterpolatedFixedElapsedTime`** is the blended timestamp on the fixed timeline represented by the current presentation frame (matching `Interpolated<T>`). It lies between the previous and latest fixed states, holds while fixed update is paused, and jumps on snapshot restore, fast-forward, or dropped steps. Use it to keep presentation effects synchronized with interpolated positions: `progress = (world.InterpolatedFixedElapsedTime - startFrame * world.FixedDeltaTime) / duration`.

When fixed update falls behind real time and a frame spends longer than `WorldSettings.MaxSecondsForFixedUpdatePerFrame` (default 1/3 s; `null` disables the cap) catching up, the frame drops any remaining unsimulated steps. The simulation slows down smoothly while remaining deterministic.

For single-stepping and pausing, `WorldAccessor` also exposes `IsPaused`, `FixedIsPaused`, and `StepFixedFrame()`. Fast-forward and single-step count frames directly, so they reach their target regardless of time scale. If your simulation should use `FixedFrame` exclusively as a discrete tick counter, set `WorldSettings.AssertNoTimeInFixedPhase = true` (throws `InvalidOperationException` on `WorldAccessor` when checks are enabled, and returns `float.NaN` in jobs).

### Phase-aware DeltaTime

`DeltaTime` returns the step for the system's phase:

```csharp
// In a fixed-update system: DeltaTime == FixedDeltaTime
public partial class PhysicsSystem : ISystem
{
    [ForEachEntity(MatchByComponents = true)]
    void Execute(ref Position pos, in Velocity vel)
    {
        pos.Value += vel.Value * World.DeltaTime;
    }
}

// In a presentation system: DeltaTime == VariableDeltaTime
// (AnimState must be marked [VariableUpdateOnly] in its template to write here)
[ExecuteIn(SystemPhase.Presentation)]
public partial class AnimationSystem : ISystem
{
    [ForEachEntity(MatchByComponents = true)]
    void Execute(ref AnimState state)
    {
        state.Time += World.DeltaTime;
    }
}
```

Fixed-time values are also readable from presentation systems via `World.FixedDeltaTime` and `World.FixedElapsedTime`.

## Deterministic RNG

Trecs provides a deterministic `Rng` struct seeded from `WorldSettings.RandomSeed` (defaults to `null`, which seeds from `Environment.TickCount`).

```csharp
// Phase-aware (Fixed or Variable systems; Unrestricted callers must use FixedRng / VariableRng)
float value = World.Rng.Next();              // [0, 1)
float range = World.Rng.NextFloat(0f, 10f);  // [min, max)

// Phase-specific
float fixedRand = World.FixedRng.Next();
float varRand = World.VariableRng.Next();
```

`Rng` is a value type returned by **`ref`** (usable in both C# and Burst struct systems). Assigning `var rng = World.Rng;` copies the struct and never advances the world's stream — always take a `ref` when making multiple draws:

```csharp
ref var rng = ref World.Rng;
float x = rng.Next();
float y = rng.Next();
```

When creating a standalone stream, pass an explicit seed (`new Rng(seed)`); `default(Rng)` / `new Rng()` has an all-zero state and throws `InvalidOperationException` on draw when checks are enabled.

Fork the RNG for independent sub-sequences:

```csharp
var forked = World.Rng.Fork();
// forked produces an independent stream; Fork() advances the parent stream
```

Set a fixed seed for reproducible runs:

```csharp
var settings = new WorldSettings { RandomSeed = 42 };
```

!!! warning
    For deterministic replay, always use `World.Rng` — never `UnityEngine.Random` or `System.Random` (flagged by `TRECS130` in fixed systems). External RNG sources are not captured in recordings.

## Time in jobs

`ConcurrentWorld` provides phase-aware time and frame counters inside Burst jobs:

```csharp
float dt = world.DeltaTime;
float elapsed = world.ElapsedTime;
int frame = world.Frame;
int fixedFrame = world.FixedFrame;
```
