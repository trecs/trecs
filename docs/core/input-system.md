# Input System

A Trecs simulation is **deterministic**: given the same starting state, every run produces the same world. Values entering from outside the simulation are not deterministic — keyboard/mouse/gamepad state, network packets, system clocks, and asset-load timings. The input system provides a controlled gateway for those values in a form that recording and playback can capture and replay losslessly.

Despite the name, "input" is not limited to player controls — it covers **any non-deterministic value entering the simulation**. Network messages, wall-clock readings, and responses from external services all use the same pipeline.

How it works:

- Mark template fields with `[Input]`.
- Inside an `[ExecuteIn(SystemPhase.Input)]` system (or an `AccessorRole.Unrestricted` accessor), call `handle.AddInput<T>(World, value)`. Input systems run just before each fixed step, in lockstep with the simulation — see the [phase diagram](systems.md#phase-diagram).
- The queued value is applied to the target entity at the start of the upcoming fixed step (before `[OnInputsApplied]` hooks and `Fixed` systems run).

When the [Trecs Player window](../editor-windows/player.md) records, every `AddInput` call is captured alongside its target frame. During scrub or replay, `Input`-phase systems are disabled and recorded inputs are replayed on the exact frames they originally targeted, so the simulation sees byte-identical input on every playback.

## Marking input fields

Mark template fields with `[Input]`:

```csharp
public partial class SnakeGlobals : ITemplate, IExtends<TrecsTemplates.Globals>
{
    [Input(MissingInputBehavior.Retain)]
    MoveInput MoveInput = default;
}
```

`MissingInputBehavior` controls what happens when no input is queued for a frame:

| Value | Effect |
|-------|--------|
| `Retain` | Keep the previous frame's value |
| `Reset` | Zero-clear the component buffer (`default(T)`) |

`Retain` fits sustained intent (for example, holding a movement direction). `Reset` fits one-shot signals (for example, a fire button pressed on one frame).

The choice also affects recording size. `Retain` lets the recorder omit successive frames with the same queued value; `Reset` omits frames where `default(T)` is enqueued.

## Queuing input

Among system phases, `AddInput<T>(world, value)` is only callable from `[ExecuteIn(SystemPhase.Input)]` systems (standalone `AccessorRole.Unrestricted` accessors are also allowed). Input systems run once per fixed step (zero or more times per Unity `Update`, depending on catch-up — see [Per-frame execution order](systems.md#phase-diagram)). Queueing more than one input for the same `(entity, component)` in the same fixed frame asserts when checks are enabled.

For **sustained** inputs (held keys, analog axes), read directly in `Execute()`:

```csharp
[ExecuteIn(SystemPhase.Input)]
public partial class PlayerInputSystem : ISystem
{
    public void Execute()
    {
        var dir = new float2(Input.GetAxis("Horizontal"), Input.GetAxis("Vertical"));
        World.GlobalEntityHandle.AddInput(World, new MoveInput { RequestedDirection = dir });
    }
}
```

For **one-shot** inputs (key-down events), Unity only reports the event on the variable frame the key was pressed. If a fixed step doesn't run on that frame, an `Execute()` poll would miss it. Capture the event at variable cadence and forward the latest value in `Execute()`:

```csharp
[ExecuteIn(SystemPhase.Input)]
public partial class SnakeInputSystem : ISystem
{
    int2 _pendingDirection;

    // Called every rendered frame (e.g., from MonoBehaviour.Update or an EarlyPresentation system)
    public void CaptureInput()
    {
        if (Input.GetKeyDown(KeyCode.W)) _pendingDirection = new int2(0, 1);
        else if (Input.GetKeyDown(KeyCode.S)) _pendingDirection = new int2(0, -1);
        else if (Input.GetKeyDown(KeyCode.A)) _pendingDirection = new int2(-1, 0);
        else if (Input.GetKeyDown(KeyCode.D)) _pendingDirection = new int2(1, 0);
    }

    public void Execute()  // runs just before each fixed step
    {
        if (_pendingDirection.x != 0 || _pendingDirection.y != 0)
        {
            World.GlobalEntityHandle.AddInput(
                World,
                new MoveInput { RequestedDirection = _pendingDirection });
            _pendingDirection = int2.zero;
        }
    }
}
```

Call `handle.AddInput<T>(World, value)` on any `EntityHandle` or `EntityIndex` to target a specific entity.

## Reading input

Input components read like any other component during fixed update:

```csharp
public partial class ProcessInputSystem : ISystem
{
    void Execute([FromGlobalEntity] in MoveInput input)
    {
        // input.RequestedDirection is the value AddInput supplied this frame,
        // or the prior frame's value (Retain) / default (Reset) if none was queued.
    }
}
```

`[Input]` components are read-only in all system phases — including `Input` systems themselves. Values enter an `[Input]` field only through `handle.AddInput<T>(world, value)` (gated to `Input`-phase systems and `Unrestricted` accessors). A direct `.Write` throws `InvalidOperationException` when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled (only `Unrestricted` accessors may write directly).

## Variable-sized input payloads

Plain `[Input]` components hold fixed-size data. When an input value is variable-sized or large (a command list, network packet, or shared asset), use an **input-scoped** handle on the `[Input]` field — allocated via `TrecsArray.AllocInput<T>` (for variable-length unmanaged arrays), `NativeHeapPtr.AllocInput<T>`, `NativeBlobRef.AllocInput<T>`, `BlobRef.AllocInput<T>`, or `ObjectRef.AllocInput<T>`. Input-scoped allocations are read-only, require no `Dispose`, and are freed automatically when the input frame retires; native input handles and `TrecsArray<T>` are also readable in Burst.

See [Pointers — input-scoped pointers and arrays](../experimental/pointers.md#input-pointer-types) for allocation patterns, runtime input-scope validation, and compile-time rules (`TRECS122` and `TRECS123`).

## See also

- [Sample 11 — Snake](../samples/11-snake.md) — full keyboard-driven input wired to a recordable global entity.
- [Trecs Player Window](../editor-windows/player.md) — records every `AddInput` call into a scrubbable buffer and replays them on playback.
