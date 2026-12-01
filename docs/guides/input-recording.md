# Input recording and replay

XGrid can record the four-pad input stream and replay it from a save state.
Recording and replay run in the core, which samples the same `XGDI` records the
guest reads and applies the recorded samples at the same emulated times. The
shell only chooses the file and asks the core to start or stop.

Input recording needs **in-process core hosting**, like video recording and the
other live recording tools. A separate core process does not expose its input
stream over the control channel.

## Record input

1. Power on the game in in-process mode.
2. Save a state with `F6` or **Emulation > Save State**. This is the state you
   will load before replaying.
3. Choose **Emulation > Record Input...**.
4. Play. The core writes a sample only when a pad changes.
5. Choose **Emulation > Stop Input Recording** when you are done.

The file is written to:

```text
<data>/recordings/input-YYYYMMDD-HHMMSS.xgin
```

The Activity log names the file when recording stops. Input recording is
independent of video recording, so both can run at the same time.

## Replay input

1. Load the save state you saved before recording with `F7` or
   **Emulation > Load State**.
2. Choose **Emulation > Replay Input...** and select the `.xgin` file.
3. Play, pause, step one frame or use fast-forward as usual.
4. Choose **Emulation > Stop Input Replay** to return to the live pads.

The replay uses the core's virtual clock, not wall-clock time. Pausing stops the
replay, a single frame step advances it by one frame, and fast-forward keeps the
same input timing relative to the emulated machine. When the last sample is
reached, the core holds that input state until you stop the replay; the Activity
log reports that the end was reached.

## Why a save state is required

The recording stores input, not the machine. Loading the save state restores the
guest's RAM, devices and disc position, then the replay restores the pad history.
Without the matching state the same button presses apply to a different moment
in the game and the result will not be reproducible.

A recording made in one title can be selected while another title runs, but the
shell warns when the title IDs differ. Use the state from the same title and the
same point in the game.

## File format

The `.xgin` file is a small stable container:

| Field | Size | Meaning |
| --- | --- | --- |
| Magic | 4 bytes | `XGIR` |
| Version | 2 bytes | `1` |
| Header size | 2 bytes | `64` |
| Pad count | 4 bytes | `4` |
| Sample size | 4 bytes | `144` |
| Start frame | 8 bytes | Guest frame at record start |
| Title ID | 4 bytes | XBE title ID, or zero |
| Reserved | 36 bytes | Zero |
| Samples | 144 bytes each | Virtual-time offset, guest frame and four 32-byte pad records |

Samples are in nondecreasing virtual-time order. A truncated or structurally
invalid file is rejected before the core starts replaying it; a sample time that
goes backwards later in the file is reported during playback.

## Limits

- Only the input stream is recorded here; video recordings capture the core's
  audio separately.
- The shell does not capture a save state automatically. Save one immediately
  before starting the recording.
- Replay needs the state that was current when recording started. Loading a
  different state produces different gameplay even though the inputs are the
  same.
- The recording contains all four Xbox pad records, including digital buttons,
  sticks and triggers. Rumble output is not recorded. Chihiro JVS, light-gun
  and card input use a different path and are not captured.

## Related pages

- [Controllers and input](input.md)
- [Save states](save-states.md)
- [Video recording and instant replay](recording.md)
- [Data folders](../reference/data-folders.md)
- [The native core](../development/core.md)
