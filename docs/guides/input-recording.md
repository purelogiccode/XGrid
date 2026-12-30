# Input recording and replay

XGrid can record the four-pad input stream, edit it on a timeline, rerecord a
segment from a save state and verify deterministic replay. Recording and replay
run in the core, which samples the same `XGDI` records the guest reads and
applies the recorded samples at the same guest frames. The shell only chooses
the file and the edit operations; it never receives or rewrites the input stream
or the picture.

## Record input

1. Power on the game.
2. Choose **Emulation > Record Input...** or use **TAS studio > Record from
   state**. Both save a matching start state, bind the recording to it and
   resume; TAS studio stays paused until you resume from the page.
3. Play. The core writes a sample only when a pad changes.
4. Choose **Emulation > Stop Input Recording** or **Stop recording**.

The file is written to:

```text
<data>/recordings/input-YYYYMMDD-HHMMSS.xgin
```

The Activity log names the file when recording stops. Input recording is
independent of video recording, so both can run at the same time.

## Replay input

1. Choose **Emulation > Replay Input...** or **TAS studio > Play from start**.
   Both load the bound save state automatically when the recording has one. For
   a legacy or unbound recording, load the matching save state with `F7` or
   **Emulation > Load State** first.
2. Play, pause, step one frame or use fast-forward as usual.
3. Choose **Emulation > Stop Input Replay** or **Stop replay** to return to the
   live pads.

The replay is aligned to guest frames, not wall-clock time. Pausing stops the
replay, a single frame step advances it by one frame, and fast-forward plays the
same frame sequence faster. The virtual-time offsets are kept for the timeline
readout. When the last sample is reached, the core holds that input state until
you stop the replay; the Activity log reports that the end was reached.

## TAS studio

**View > TAS studio** is the complete authoring workflow. The timeline draws a
frame ruler, markers, a frame readout and four input lanes (players 1–4) from
the loaded `.xgin`. Clicking or dragging the timeline moves the cursor; **Seek to
cursor** loads the bound save state, replays the prefix and pauses at the
cursor. **Pause/Resume** and **Step frame** drive the core from the same page.

- **Record from state** saves a matching save state, pauses on the restored
  state, records the input stream from that point and loads the result into the
  timeline. The matching snapshot name is stored in the timeline sidecar.
- **Rerecord from cursor** loads the bound start state, replays the movie to the
  cursor, pauses and starts recording a replacement tail. **Stop rerecord**
  stops the new tail and splices it onto the prefix; the original start-state
  hash stays bound to the combined movie.
- **Insert input** / **Delete input** add or remove one pad's input change at
  the cursor. **Clear selection input** neutralizes all four pads across the
  selected frame range.
- **Markers** label frames on the timeline and can be jumped to or removed.
- **Export segment...** writes the selected frames as a standalone `.xgin`.
  Exports that start at frame zero keep the bound save state; a segment starting
  later has no portable state hash and needs a save state from that point when
  replayed.
- The **Input display** shows the timeline state at the cursor or the live
  shell pads. **Draw input display over the picture (core overlay)** is drawn
  by the core into its own picture; the shell never overlays a frame.
- **Verify deterministic replay** loads the bound state and replays to the
  cursor twice, comparing the guest RAM hash and the core-side frame hash for
  both runs.

## Why a save state is required

The recording stores input, not the machine. Loading the save state restores the
guest's RAM, devices and disc position, then the replay restores the pad history.
Without the matching state the same button presses apply to a different moment
in the game and the result will not be reproducible.

Version 2 recordings bind the input stream to the core build, title ID and the
guest RAM hash at recording start. The core refuses a replay when the build,
title or loaded state does not match, and TAS studio loads the bound snapshot
before replaying. A legacy version 1 recording remains readable by the Emulation
menu, but it has no state binding and TAS studio requires a bound recording.

## Core2 (xbased)

Core2 implements the same `INPUT` commands and `.xgin` version 2 container.
xbased samples the pads at the guest's controller poll through recorded
upstream hooks, using the guest frame count, and replay replaces the pad state
at that same poll. Steel Battalion ports use their own report hook and packed
seven-word state, so their full controller state is recorded and replayed too;
`INPUT PLAY UNTIL` and `INPUT RERECORD START` pause at the
target frame the same way. Recordings carry Core2's manifest version and build,
so a Core2 recording is refused by the primary core and a primary recording is
refused by Core2, and Core2 save states are likewise not interchangeable with
primary snapshots. Core2's `FRAME HASH` hashes the game picture of its presented
frame (without overlays) inside the core and returns only the 32-bit hash,
geometry and frame count.

## File format

The `.xgin` file is a small stable container. Version 2 is 128 header bytes;
version 1 files with a 64-byte header remain readable.

| Field | Size | Meaning |
| --- | --- | --- |
| Magic | 4 bytes | `XGIR` |
| Version | 2 bytes | `2` (or legacy `1`) |
| Header size | 2 bytes | `128` (or legacy `64`) |
| Pad count | 4 bytes | `4` |
| Sample size | 4 bytes | `144` |
| Start frame | 8 bytes | Guest frame at record start |
| Title ID | 4 bytes | XBE title ID, or zero |
| Flags | 4 bytes | Zero |
| State hash | 4 bytes | FNV-1a hash of guest RAM at record start, or zero |
| Core version | 16 bytes | UTF-8 core version, null padded |
| Core commit | 48 bytes | UTF-8 core commit, null padded |
| End frame | 8 bytes | Guest frame at record stop |
| End offset | 8 bytes | Virtual-time offset at record stop, in nanoseconds |
| Reserved | 8 bytes | Zero |
| Samples | 144 bytes each | Virtual-time offset (display), guest frame and four 32-byte pad records |

Samples are in nondecreasing guest-frame order; the offset is kept for the
timeline readout and does not drive replay. A truncated or structurally invalid
file is rejected before the core starts replaying it; a sample time that goes
backwards later in the file is reported during playback. TAS studio stores
timeline markers and the bound snapshot name in `<recording>.xgin.tas.json`
beside the movie.

## Determinism checks

The core exposes `FRAME HASH` for the currently presented frame. The core reads
its own picture and returns only a 32-bit hash and geometry, so verification
never sends a frame to the shell. `MEMORY HASH` hashes guest RAM. Comparing both
values for two replays from the same bound save state proves that the input
stream, memory and picture are deterministic.

## Limits

- Only the input stream is recorded here; video recordings capture the core's
  audio separately.
- Both **Emulation > Record Input...** and TAS studio **Record from state** save
  a matching start state automatically and bind the recording to it.
- Replay needs the state that was current when recording started. Loading a
  different state is refused by the core for version 2 recordings.
- The recording contains all four Xbox pad records, including digital buttons,
  sticks and triggers. Rumble output is not recorded. Chihiro JVS, light-gun
  and card input use a different path and are not captured.

## Related pages

- [Controllers and input](input.md)
- [Save states](save-states.md)
- [Video recording](recording.md)
- [Data folders](../reference/data-folders.md)
- [The native core](../development/core.md)
