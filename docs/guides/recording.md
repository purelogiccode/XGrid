# Video recording and instant replay

XGrid records the emulated picture from inside the core. On a build with x264,
the core encodes H.264 and writes a standard MP4 file; a build without x264
falls back to MJPEG AVI 1.0. The shell only chooses the file name and settings;
it never receives, copies or re-encodes the picture. Encoding and container
writes run on one core worker, so a recording does not stall the presented
picture; a full queue drops the newest frame and reports it in `STATS`.

Recording and instant replay work through the control channel. The core always
captures its own picture; the shell sends only the destination path and
settings. There is no shell-side
capture.

## Record a video

| Action | Shortcut | Menu |
| --- | --- | --- |
| Start or stop recording | `F9` | **View > Record Video** / **Stop Recording** |
| Save the instant replay | `Ctrl+F9` | **View > Save Instant Replay** |
| Open the video folder | - | **File / View > Open Recordings Folder** |

The toolbar also has a **Record** button that changes to **Stop** while a
recording is active.

Recording starts with the next composed frame, which also fixes the picture
size. If the game changes resolution during a recording, the core finalizes the
file and stops; start a new recording. The file is finalized when you stop,
power off, close the game or close XGrid.

Recordings include the core's mixed audio. The APU buffer is captured next to
the video and muxed as 48 kHz stereo PCM; the shell never touches the samples.

## Instant replay

When **Instant replay** is on (the default), the core keeps the last 30 seconds
of encoded samples in memory. Press `Ctrl+F9` at any time to write that history
to a video file. The replay ring keeps collecting after a save; only stopping
the console or turning the feature off releases it.

The defaults are:

| Option | Default | Range |
| --- | --- | --- |
| Frame rate | 60 fps | 1-120 fps |
| Video quality | 80 | 1-100 |
| Replay length | 30 seconds | 1-120 seconds |

At 60 fps, 30 seconds is 1,800 encoded frames. Higher quality or a longer ring
uses more memory; the core caps the ring at 7,200 frames.

Change these values under **Settings > Graphics > Video recording and replay**.
The replay settings apply to the running machine when you save the settings
page; a new recording uses the current frame rate and quality.

## Where the files go

Videos are written to:

```text
<data>/recordings/
```

| Kind | Pattern |
| --- | --- |
| Live recording | `recording-YYYYMMDD-HHMMSS.mp4` |
| Saved replay | `replay-YYYYMMDD-HHMMSS.mp4` |

Builds without x264 use `.avi` instead. Two files written in the same second get
`-1`, `-2` and so on. The folder is documented in
[Data folders](../reference/data-folders.md).

## Format and limits

- Container: MP4 (`ftyp`/`mdat`/`moov`) with one H.264 video track and one PCM
  audio track when x264 is available.
- Codec: H.264 High profile, 4:2:0, encoded by x264 in the core. The writer uses
  64-bit chunk offsets, so MP4 files are not limited by the AVI 1.0 4 GiB
  boundary.
- Fallback: builds without x264 write AVI 1.0 (`RIFF`/`AVI `) with one MJPEG
  video stream, one PCM audio stream and one `idx1` index. AVI 1.0 uses 32-bit
  sizes, so the writer stops cleanly at 4 GiB and leaves a playable file.
- Audio: 48 kHz, stereo, signed 16-bit PCM. MP4 uses the QuickTime `sowt`
  sample entry, which FFmpeg, mpv and VLC read as `pcm_s16le`. AVI uses the
  standard PCM `auds` stream.
- If the emulator runs slower than wall-clock time while encoding, the captured
  audio is resampled to the video duration so the tracks stay aligned.

## What is recorded

The core samples the same composed picture it presents: the guest frame, the
selected presentation filter, the colour adjustments and the overscan crop,
with the core's own scaling. Integer scaling only changes the window
presentation. Shell chrome such as the toolbar, log dock, notifications and
dialogs is never included, and the core's presentation overlays are not sampled
either.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| **Record** does nothing | Check the Activity log for a recorder error; the core must be running and the destination folder writable. |
| The button is disabled | No console is running, or the core does not answer the record command. |
| A recording stops by itself | The game changed resolution, the disk is full, or an AVI fallback build reached its 4 GiB limit. The Activity log names the reason. |
| `Ctrl+F9` reports an empty replay | Instant replay is off, the console just started (the ring has no frames yet), or the core is paused. |
| The file plays without sound | The guest may be muted or the title may be silent; the recorder captures the APU mix, not host volume. Check the core log and the game's audio settings. |
| The replay is shorter than expected | The ring only holds the configured number of frames; a long pause or a slow host produces fewer samples. |

## Related pages

- [Input recording and replay](input-recording.md)
- [Display and filters](display.md)
- [Screenshots](screenshots.md)
- [Settings](settings.md)
- [Data folders](../reference/data-folders.md)
- [The native core](../development/core.md)
