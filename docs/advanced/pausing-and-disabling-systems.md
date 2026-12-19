# Pausing and Disabling Systems

Trecs provides two independent mechanisms for skipping a system's `Execute()` on a tick. They differ in determinism guarantees, surface, and intent.

| | Channel disable | Paused |
|---|---|---|
| API | `WorldAccessor.SetSystemEnabled(idx, channel, bool)` | `WorldAccessor.SetSystemPaused(idx, bool)` |
| Caller role | `Variable` or `Unrestricted` only (not `Fixed`) | `Fixed` or `Unrestricted` only |
| Snapshot / replay | **Not** included — ephemeral | **Included** — round-trips through serialization |
| Intended for | Editor inspector, recording playback, debug menus, manual overrides | Game logic that pauses systems as part of game state (UI overlays, cutscenes) |

A system runs on a tick **if and only if** no channel has disabled it **and** it is not paused. Both enable bits and pause flags live in native storage, so `SetSystemEnabled`, `IsSystemEnabled`, `SetSystemPaused`, `IsSystemPaused`, and `IsSystemEffectivelyEnabled` work in Burst struct systems as well as C#.

Note: Systems that omit `Execute()` (ordering markers or callback/hook-only systems) have `SystemEntry.HasExecute == false`; pausing or disabling them has no effect, and the [Hierarchy window](../editor-windows/hierarchy.md) hides the enable toggle for them. (For pausing the entire world rather than individual systems, see `WorldAccessor.IsPaused` and `WorldAccessor.FixedIsPaused` — neither is serialized.)

## Channels — non-deterministic toggles

Each system has an independent disable bit per `EnableChannel`, so different subsystems own separate channels without overwriting each other:

```csharp
[Flags]
public enum EnableChannel
{
    Editor   = 1 << 0,  // Trecs Hierarchy inspector toggle
    Playback = 1 << 1,  // Recording playback silences input systems via this channel
    User     = 1 << 2,  // Application-side user code
}
```

Game-host / editor code calls these on a `Variable` or `Unrestricted` `WorldAccessor`:

```csharp
accessor.SetSystemEnabled(systemIndex, EnableChannel.User, false);  // disable
accessor.SetSystemEnabled(systemIndex, EnableChannel.User, true);   // re-enable
bool enabled = accessor.IsSystemEnabled(systemIndex, EnableChannel.User);
```

Channel state defaults to "all enabled" at world init and is **not part of snapshot/restore or recording state** — using it for simulation-affecting pauses will desync.

## SetSystemPaused — deterministic pause

`SetSystemPaused` is a per-system flag that **is** part of serialized world state, so it survives snapshot/restore and round-trips through recording playback. Use it for any pause that affects the simulation and must replay identically (e.g. UI menu popup).

Called from a system or initialization code via `WorldAccessor`:

```csharp
accessor.SetSystemPaused(systemIndex, true);
accessor.SetSystemPaused(systemIndex, false);
bool paused = accessor.IsSystemPaused(systemIndex);
```

Like other deterministic-state mutations, this requires a `Fixed` or `Unrestricted` `WorldAccessor` (calling it through a `Variable`-role accessor throws `InvalidOperationException` when safety checks are enabled).

## Combined query

`IsSystemEffectivelyEnabled` reports whether a system will run on the next tick — `true` if and only if no channel has disabled it and it is not paused. Available on both `World` and `WorldAccessor` (including in Burst):

```csharp
bool willRun = world.IsSystemEffectivelyEnabled(systemIndex);
```

## Building your own grouping

Trecs has no built-in `[SystemGroup]` for bulk pause/unpause. Use `GetSystems()` (C# only, on `World` or `WorldAccessor`) to inspect registered systems and build whatever grouping your game needs:

```csharp
IReadOnlyList<SystemEntry> systems = world.GetSystems();
SystemEntry entry = systems[systemIndex];
//   entry.System           — the ISystem instance
//   entry.Phase            — Input / Fixed / EarlyPresentation / Presentation / LatePresentation
//   entry.HasExecute       — false for systems without Execute()
//   entry.DebugName        — human-readable name
//   entry.DeclarationIndex — stable index for use with SetSystemEnabled / SetSystemPaused
```

## Related

- [Accessor Roles](accessor-roles.md) — why `SetSystemPaused` requires a `Fixed`-role accessor and `SetSystemEnabled` doesn't.
- [Trecs Player Window](../editor-windows/player.md) — uses `EnableChannel.Playback` to silence input systems automatically while a recording is being replayed.
- [Hierarchy Window](../editor-windows/hierarchy.md) — the editor surface for `EnableChannel.Editor` toggles.
