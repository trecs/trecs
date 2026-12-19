# Trecs Player Window

The **Trecs Player** is the editor's transport for a running world: record a session, scrub back, replay forward, fork the timeline, pin labeled bookmarks, and load saved recordings or snapshots — all without leaving Play mode. Use it to diagnose transient bugs ("what was the state two seconds before that crash?") and capture reproducible fixtures.

**To open it:** `Window > Trecs > Player`. Worlds appear in the dropdown automatically once initialized. Most settings (auto-record, anchor cadence, scrub-cache caps) are `EditorPrefs`-backed — tune them outside Play mode and they apply the next time a world starts.

<figure markdown>
  ![The Trecs Player window mid-recording with markers visible on the timeline](../images/player-overview.png){ width="500" }
  <figcaption>The Trecs Player against a live world, capturing a recording.</figcaption>
</figure>

## Layout

The window stacks four rows top-to-bottom:

| Row | Contents |
|---|---|
| **World dropdown** | One row per registered `World`. Hidden when 0 or 1 worlds exist. |
| **Recording header** | Current recording name (`(no recording)` when stopped, `(unsaved)` for an unsaved buffer, or the saved name in bold blue), state badge, speed dropdown, and More Actions (`⋮`) menu. |
| **Transport** | Record, ⏮ ◂ ▶ ▸ ⏭, Loop, Bookmark (`★`). |
| **Timeline** | Slider (with numeric frame input field), adaptive time ruler, anchor/bookmark markers, and bottom status/buffer overlays. |

If a replay diverges from recorded checksums during Playback, a red **desync banner** appears below the timeline (with a **Dump Desync Diff** button when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled, writing flat-path diff files to `Library/com.trecs/desync_diff/`).

## State badge

| Badge | Meaning |
|---|---|
| **LIVE** | Not recording. The world is running without capturing a buffer (Record not pressed, or **Auto-Record** is off). |
| **REC** | Recording at the live edge of the buffer. |
| **PLAY** | Scrubbed back from the live edge, or playing a recording loaded from disk. Live input systems are silenced; captured input drives the world verbatim. |
| **⏸ suffix** | Paused. The play button turns green while paused. |

REC switches to PLAY when you scrub back or load a saved recording. To return from PLAY to REC, press **Record** to fork (see below).

## Transport row

| Button | Shortcut | Behavior |
|---|---|---|
| **● Record** | `R` | Context-sensitive. In LIVE, starts capturing. In REC, stops and discards the buffer. In PLAY, **forks** at the current scrub frame: keeps state up to here as the new live edge, drops everything after, and resumes capture. |
| **⏮ ◂ ▶ ▸ ⏭** | `Home` `←` `Space` `→` `End` | Standard transport. ◂/▸ step one frame; ⏮/⏭ jump to buffer start / live edge. `Shift+←/→` jump to the previous / next anchor. |
| **↻ Loop** | `L` | PLAY only. Rewinds to the first frame at the end of the recording instead of pausing. Session-local, not an EditorPref. |
| **★ Bookmark** | `B` | REC and PLAY (whenever a recording buffer is active). Prompts for a label and pins a timeline bookmark at the current frame. Bookmarks appear as bright markers and are saved inside the `.trec` recording. Click to jump; right-click to remove. |

## Timeline

The slider commits a `JumpToFrame` on pointer release; while dragging, a throttled commit fires at most every 150 ms so the world updates continuously without re-simulating every frame. You can also type an exact frame number into the slider's numeric input field. The hover indicator displays the hovered frame number and signed time offset from the **current frame**.

Two marker kinds appear above the slider:

- **Anchors** — faint ticks at the recorder's anchor cadence. Scrubs and desync recoveries start from the nearest anchor.
- **Bookmarks** — taller, brighter pins created with the `★` button. Hover to see the label; left-click jumps and right-click removes.

## Speed dropdown

Clicking the speed button opens a menu of presets (`0.1×`, `0.25×`, `0.5×`, `1×`, `2×`, `4×`, `8×`). It tints amber whenever the multiplier is not `1×`.

## Recording vs bookmark vs snapshot

Three concepts work together:

| Concept | What it captures | When useful |
|---|---|---|
| **Recording (`.trec`)** | A scrubbable time-range buffer containing anchors, bookmarks, and captured input history for verbatim replay. | Rewinding seconds back to reproduce and inspect a bug. |
| **Bookmark (`★`)** | A labeled frame marker stored *inside* a recording buffer. | Marking notable moments along a timeline so you can jump back quickly. |
| **Standalone snapshot (`.snap`)** | A single-frame world state saved to disk with no input history. | Saving an exact state as a QA fixture or revert point. Loading a snapshot restores that frame and restarts a fresh recording if recording was active before the load. |

## More Actions (`⋮`) menu

The kebab (`⋮`) button opens a menu for actions that do not fit on the transport row. Unavailable entries are grayed out (for example, **Save Recording** is disabled until a buffer exists).

| Group | Entry | Notes |
|---|---|---|
| Recording | New Recording | Resets the in-memory buffer. Disabled while not recording. |
|  | Save Recording | Overwrites the current name. Disabled until the buffer has content. |
|  | Save Recording As… | Prompts for a new name. |
|  | Load Recording / *…* | Submenu of saved recordings. Loading switches the badge to PLAY. |
|  | Delete Recording '*name*' | Deletes the on-disk file backing the loaded recording. |
| Snapshot | Save Snapshot… | Prompts for a name; saves the current frame as a standalone `.snap` file. |
|  | Load Snapshot / *…* | Submenu of saved snapshots. Restores world state to the snapshot's frame. |
| Playback only | Trim / Before frame *N* | Drops anchors before the current frame while retaining the closest anchor at or before frame *N* so the current frame remains reachable. |
|  | Trim / After frame *N* | Drops anchors after the current frame. The on-disk file is untouched. |
| Misc | Settings… | Opens the modal Settings popup. |
|  | Help… | Opens an inline help popup with shortcuts and concepts. |

The full library — rename, multi-select delete, and reveal in file browser — lives in the [Saves window](saves.md).

## Settings

**More Actions (`⋮`) → Settings…** opens a modal popup with recorder settings. Values persist via `EditorPrefs` and are editable outside Play mode.

| Field | What it controls |
|---|---|
| **Auto-Record** | Starts capturing automatically when a Trecs world initializes in Play mode (while the Player window is open). When off, press **Record** to capture on demand. |
| **Anchor interval (s)** | Simulated seconds between persisted anchor captures. Anchors survive save/load and bound how far back a scrub or desync recovery resimulates. |
| **Scrub-cache interval (s)** | Simulated seconds between transient in-memory scrub-cache captures. Smaller intervals make recent-frame scrubbing faster. |
| **Max anchor count** | Maximum persisted anchors (`0` = unbounded). Oldest anchors are dropped once the cap is reached. |
| **Max scrub-cache (MB)** | Maximum memory for the in-memory scrub cache (`0` = unbounded). Oldest cache entries are dropped once the cap is reached. |

**Save** writes values to `EditorPrefs` and applies them immediately to active recorders. **Reset to defaults** restores the default settings without committing until you click **Save**.

## Keyboard shortcuts

When the window has focus:

| Shortcut | Action |
|---|---|
| `Space` | Play / Pause |
| `Home` / `End` | Jump to buffer start / live edge |
| `←` / `→` | Step back / forward one frame |
| `Shift+←` / `Shift+→` | Jump to previous / next anchor |
| `R` | Record (start / stop / fork) |
| `L` | Loop (PLAY only) |
| `B` | Bookmark the current frame (REC and PLAY) |

## Multi-world

In a multi-world scene, the dropdown selects which world the Player drives. Each world has its own recorder; the transport, timeline, and More Actions (`⋮`) menu operate on the selected world. The dropdown is hidden when 0 or 1 worlds exist.

## From game code

The recorder runs outside the editor too. `TrecsRewindBuffer`, `TrecsRecordingSession`, `TrecsRecordingSessionRegistry`, `BundleRecorder`, `BundleReplayer`, and `RecordingBundle` all live in the `Trecs` namespace. Game-side rewind, in-game replay viewers, and bug recorders acquire a shared lease on a world's session just as the Player window does:

```csharp
var lease = TrecsRecordingSessionRegistry.Acquire(world);
var session = lease.Session;
session.AutoRecorder.AnchorIntervalSeconds = 5f; // settings apply to the shared session
session.StartAutoRecording();
session.JumpToFrame(target);

// On teardown:
lease.Dispose();
```

Each world has at most one shared session. `Acquire` creates it on the first lease and disposes it when the last lease is disposed. Because the Player window holds its own lease while open, game code and the window share one session, and closing the window does not dispose a session that game code still holds. In the editor, saved Player settings apply when the session is first created, so override them after `Acquire`.

`TrecsRewindBuffer.Desynced` fires on the first frame where a replay's checksum diverges from the recorded checksum (pausing Play mode in the editor). Call `TrecsRewindBuffer.DumpDesyncDiff` in any build to write both the recorded and diverged states at that frame as two flat-path text files for diffing. Native-heap allocations appear as individual entries; when `ENABLE_UNITY_COLLECTIONS_CHECKS` or `UNITY_DOTS_DEBUG` is enabled, C# allocation sites include the file and line number (Burst call sites fall back to slot indices). In built players, default storage paths resolve under `Application.persistentDataPath/com.trecs/`.

## See also

- [Saves Window](saves.md) — library view of all on-disk recordings and snapshots, with rename, multi-select, and search.
- [Hierarchy Window](hierarchy.md) — sibling editor window for inspecting live world state alongside the Player.
- [Serialization](../experimental/serialization.md) — how managed types stored on the heap participate in recording and snapshots.
- [Snake sample](../samples/11-snake.md) — a self-contained example of a recording-driven workflow.
