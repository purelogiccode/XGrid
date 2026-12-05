# Video recording and instant replay

XGrid records the console picture **inside the core**. On a build with x264 the
core encodes H.264 and writes a standard MP4 file; a build without x264 falls
back to MJPEG AVI. The shell only chooses the name and settings, and drives the
core through its local control channel. Encoding and container writes run on a
core worker, so a recording does not stall the picture; if the encoder falls
behind, the newest frame is dropped and `STATS` reports the queue depth and
dropped count.

## Shortcuts

| Key | Action |
| --- | --- |
| `F9` | Start or stop recording |
| `Ctrl+F9` | Save the last moments from the replay buffer |
| **View > Record Video** | Same as `F9` |
| **View > Save Instant Replay** | Same as `Ctrl+F9` |
| **File / View > Open Recordings Folder** | Show the video folder |

The toolbar **Record** button changes to **Stop** while recording.

## Instant replay

The core keeps the last 30 seconds of encoded samples by default. Press
`Ctrl+F9` to write that history to a video file. The buffer keeps collecting
after a save.

Settings are under **Settings > Graphics > Video recording and replay**:

| Option | Default | Range |
| --- | --- | --- |
| Instant replay | on | on/off |
| Frame rate | 60 fps | 1-120 |
| Video quality | 80 | 1-100 |
| Replay length | 30 s | 1-120 |

At 60 fps, 30 seconds is 1,800 frames. The core caps the ring at 7,200 frames.

## Files

Videos are written to `<data>/recordings/`:

- `recording-YYYYMMDD-HHMMSS.mp4`
- `replay-YYYYMMDD-HHMMSS.mp4`

Builds without x264 use `.avi` instead. A file is finalized when you stop, power
off, close the game or close XGrid. MP4 uses 64-bit chunk offsets and is not
limited by the AVI 1.0 4 GiB boundary; the AVI fallback stops cleanly at that
limit. Recordings include the core's APU mix as 48 kHz stereo PCM: a `sowt`
PCM track in MP4 and an `auds` PCM stream in AVI. FFmpeg, mpv and VLC read both.
Captured audio is resampled to the video duration when the host runs slower
than wall-clock time, so the tracks stay aligned.

Input recording is a separate core feature; see
[Input recording and replay](Input-Recording).

See the full guide:
[Video recording and instant replay](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/recording.md).
