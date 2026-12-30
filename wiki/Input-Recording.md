# Input recording and replay

XGrid can record the four-pad input stream, edit it on a timeline, rerecord a
segment from a save state and verify deterministic replay. Recording and replay
run in the core, which samples the same `XGDI` records the guest reads and
applies the recorded samples at the same guest frames. The shell only chooses
the file or edit operation and never receives a frame.

## Record input

1. Power on the game.
2. Choose **Emulation > Record Input...** or use **TAS studio > Record from
   state**. Both save a matching start state and bind the recording to it.
3. Play. The core writes a sample only when a pad changes.
4. Choose **Emulation > Stop Input Recording** or **Stop recording**.

The file is written to:

```text
<data>/recordings/input-YYYYMMDD-HHMMSS.xgin
```

Input recording is independent of video recording, so both can run at the same
time.

## Replay input

1. Choose **Emulation > Replay Input...** or **TAS studio > Play from start**.
   Both load the bound save state automatically when present; for a legacy
   recording load the matching state with `F7` first.
2. Play, pause, step one frame or use fast-forward as usual.
3. Choose **Emulation > Stop Input Replay** or **Stop replay**.

The replay is aligned to guest frames, not wall-clock time. Pausing stops the
replay, a single frame step advances it by one frame, and fast-forward plays the
same frame sequence faster. The virtual-time offsets are kept for the timeline
readout. When the last sample is reached, the core holds that input state until
you stop the replay.

## TAS studio

**View > TAS studio** adds a timeline with a frame ruler, markers, frame counts
and four input lanes (players 1–4). Click or drag the timeline to scrub, then
use **Seek to cursor** to load the bound state and pause at the cursor; **Pause**
and **Step frame** work from the page too.

- **Record from state** saves a matching state, pauses on the restored state and
  records input from that point.
- **Rerecord from cursor** replays the prefix from the bound state, pauses at the
  cursor and records a replacement tail; **Stop rerecord** splices it in.
- **Insert input**, **Delete input** and **Clear selection input** edit pad
  changes at the cursor or across the selection.
- **Markers** label timeline frames and can be jumped to or removed.
- **Export segment...** writes the selected frames as a standalone `.xgin`.
- The **Input display** shows the timeline state or live shell pads; the overlay
  option draws it over the picture from inside the core, never as a shell layer.
- **Verify deterministic replay** replays to the cursor twice from the bound
  state and compares the guest RAM hash and the core frame hash.

## Why a save state is required

The recording stores input, not the machine. Loading the save state restores the
guest's RAM, devices and disc position, then the replay restores the pad history.
Version 2 recordings store the core build, title ID and guest RAM hash at record
start; the core refuses a replay when the build, title or loaded state does not
match. Legacy version 1 recordings remain readable from the Emulation menu but
have no state binding.

A recording made in one title can be selected while another title runs, but the
core rejects a version 2 replay when the title IDs differ.

## File format

The `.xgin` file is a small stable container. Version 2 uses a 128-byte header;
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
| State hash | 4 bytes | FNV-1a guest RAM hash at record start, or zero |
| Core version | 16 bytes | UTF-8 core version, null padded |
| Core commit | 48 bytes | UTF-8 core commit, null padded |
| End frame | 8 bytes | Guest frame at record stop |
| End offset | 8 bytes | Virtual-time offset at record stop |
| Reserved | 8 bytes | Zero |
| Samples | 144 bytes each | Virtual-time offset (display), guest frame and four 32-byte pad records |

Samples are in nondecreasing guest-frame order; the offset is kept for the
timeline readout and does not drive replay. Truncated or structurally invalid
files are rejected before playback, and a sample time that goes backwards later
in the file is reported during playback. TAS studio keeps markers and the bound
snapshot name in `<recording>.xgin.tas.json`.

## Core2 (xbased)

Core2 supports the same `.xgin` recording/replay commands and TAS studio
workflow. xbased takes input samples at the guest's controller poll (using
recorded upstream hooks) with the guest frame count, and replay replaces the
pad state at the same poll; Steel Battalion ports use their own report hook and
packed state. Core2 writes its own manifest version and build into recording
headers, so Core2 recordings and save states are not interchangeable with the
primary core's.

## Determinism checks

`FRAME HASH` hashes the core's currently presented picture internally and returns
only the hash and geometry; `MEMORY HASH` hashes guest RAM. Two replays from the
same bound state must produce identical hashes for both. On Core2 the frame hash
covers the presented game picture without overlays and reports its geometry.

## Limits

- Only the input stream is recorded here; video recordings capture the core's
  audio separately.
- Both **Emulation > Record Input...** and TAS studio **Record from state** save
  a matching start state automatically and bind the recording to it.
- Replay needs the state that was current when recording started. Version 2
  playback refuses a different state.
- Rumble output is not recorded. Chihiro JVS, light-gun and card input use a
  different path and are not captured.

## Related pages

- [Controllers and input](Input)
- [Save states](Save-States)
- [Video recording](Recording)
- [Data folders](Data-Folders)
