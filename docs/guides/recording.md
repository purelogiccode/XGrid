# Video recording

XGrid records the emulated picture from inside the core. On a build with x264,
the core encodes H.264 or AV1 and writes a standard MP4 file, preferring a
runtime-probed hardware encoder (NVENC, AMF, QSV or VideoToolbox) and falling
back to x264; a build without x264 falls back to MJPEG AVI 1.0. The shell only
chooses the file name and settings; it never receives, copies or re-encodes the
picture. The render thread submits the sample to a persistent GPU capture ring
and returns without waiting for the readback or allocating a CPU frame; the
encode worker waits for the ring slot, encodes the frame and writes the
container. A full queue drops the newest frame and reports it in `STATS`.

Recording works through the control channel. The core always captures its own
picture; the shell sends only the destination path and settings. There is no
shell-side capture.

The secondary xbased core (Core2) records its own game picture as MJPEG AVI
1.0 with 48 kHz stereo PCM audio (manifest feature `recording`). It captures
the game-only picture through xbased's JPEG path, folds the APU mix to stereo
and muxes both streams into one AVI. Its AVI header rate follows the measured
capture duration, so a slower capture still plays at real-time speed and its
audio stays aligned. **Record Video**, F9 and the recording folder work the same
way; the Core2 recording settings offer MJPEG AVI and keep the frame-rate and
quality controls. Input recording, TAS studio and `FRAME HASH` are separate
Core2 features.

## Headless proof recordings

`XGrid.Cli record` drives the same core recorder without showing the Avalonia
window or the game window: the console runs hidden with the counters-only
display sink, while the core encodes its own picture and audio to MP4 (x264 or
hardware) or MJPEG AVI (Core2). A batch records one proof video per title with
scripted input and core-written screenshots, then writes `proofs.md` with a
title table that links each video and records the core, encoder and duration,
plus `report.json`, `report.html`, an optional `youtube.json` link mapping and
`youtube-metadata.json` with a plain-text description per video for the `XGrid`
YouTube playlist. The built-in scenario records 3-minute videos at 30 fps, one
title at a time, so heavier titles keep the full duration; the JSON report
records each recording's core flavor, executable name, path, version, measured
guest FPS and frame count. The generated descriptions list the core, measured
FPS, XGrid version, video renderer configuration and resolution. See
[Command line and headless](headless.md#gameplay-proof-recordings)
for the options and output layout.

## Record a video

| Action | Shortcut | Menu |
| --- | --- | --- |
| Start or stop recording | `F9` | **View > Record Video** / **Stop Recording** |
| Open the video folder | - | **File / View > Open Recordings Folder** |

The toolbar also has a **Record** button that changes to **Stop** while a
recording is active.

Recording starts with the next composed frame, which also fixes the picture
size. If the game changes resolution during a recording, the core finalizes the
file and stops; start a new recording. The file is finalized when you stop,
power off, close the game or close XGrid.

Recordings include the core's mixed audio. The APU buffer is captured next to
the video and muxed as 48 kHz stereo PCM; the shell never touches the samples.

## Settings

The defaults are:

| Option | Default | Range |
| --- | --- | --- |
| Frame rate | 60 fps | 1-120 fps |
| Video quality | 80 | 1-100 |
| Hardware encoder | Automatic (hardware first) | Automatic, Hardware, Software (x264), NVENC, AMF, Quick Sync (QSV), VideoToolbox or AV1 |

Change these values under **Settings > Graphics > Video recording**. A new
recording uses the current frame rate, quality and encoder preference. The
Activity log reports the active encoder selected by the core when the
recording starts.

## Where the files go

Videos are written to:

```text
<data>/recordings/
```

| Kind | Pattern |
| --- | --- |
| Recording | `recording-YYYYMMDD-HHMMSS.mp4` |

Builds without x264 and Core2 use `.avi` instead. Two files written in the same second get
`-1`, `-2` and so on. The folder is documented in
[Data folders](../reference/data-folders.md).

## Hardware encoders

The core probes hardware encoders at run time and loads only the host's vendor
runtime (`nvEncodeAPI64.dll` and CUDA, `amfrt64.dll`/`libamfrt64.so.1`,
`libvpl-2.dll`/`libvpl.so.2`, or the macOS VideoToolbox frameworks); no vendor
runtime is bundled. If a backend is unavailable or cannot open the selected
picture size, the core falls through to the next backend and finally to x264.

| Preference | Selection |
| --- | --- |
| `auto` (default) | Probes NVENC, AMF, QSV and VideoToolbox for H.264, then x264. |
| `hardware` | Same hardware probe; falls back to x264. |
| `software` / `x264` | Forces the x264 software H.264 encoder. |
| `nvenc`, `amf`, `qsv`, `videotoolbox` | Tries that vendor's H.264 backend, then x264. |
| `av1` | Probes hardware AV1 (NVENC, AMF, QSV; VideoToolbox does not expose AV1 encoding), then x264 H.264. |

The shell's **Hardware encoder** setting sends the selected preference token
to `RECORD START <path> <fps> <quality> <encoder>` and reads the active backend
from `RECORD ENCODER` (`h264_nvenc`, `av1_nvenc`, `h264_amf`, `h264_qsv`,
`h264_videotoolbox`, `x264`, `mjpeg` or `none`). `RECORD START` accepts the
preference names in the table case-insensitively. Scripts can pass the same
optional token and query `RECORD ENCODER` directly.

## Format and limits

- Container: MP4 (`ftyp`/`mdat`/`moov`) with one H.264 or AV1 video track and
  one PCM audio track when x264 is available.
- Codec: H.264 High profile 4:2:0 (x264 or a hardware H.264 encoder) or AV1
  Main profile 4:2:0 (hardware AV1). MP4 writes `avc1`/`avcC` or `av01`/`av1C`
  sample entries. The writer uses 64-bit chunk offsets, so MP4 files are not
  limited by the AVI 1.0 4 GiB boundary.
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
selected presentation filter, the colour adjustments, FXAA/downsampling and the
crop/overscan geometry, with the core's own scaling. Integer scaling only
changes the window presentation, and a Vulkan shader preset is presentation-only
and is not part of the recording. Shell chrome such as the toolbar, log dock,
notifications and dialogs is never included, and the core's presentation
overlays are not sampled either. On an HDR host, captures read the SDR
tone-mapped display image, so both hardware and software encoders receive SDR
frames.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| **Record** does nothing | Check the Activity log for a recorder error; the core must be running and the destination folder writable. |
| The button is disabled | No console is running, or the core does not answer the record command. |
| A recording stops by itself | The game changed resolution, the disk is full, or an AVI fallback build reached its 4 GiB limit. The Activity log names the reason. |
| Requested hardware encoder is not used | The driver/runtime was unavailable or refused the picture size; the core fell back to x264. Check the encoder reported in the Activity log or query `RECORD ENCODER` to see the active backend. |
| The file plays without sound | The guest may be muted or the title may be silent; the recorder captures the APU mix, not host volume. Check the core log and the game's audio settings. |

## Related pages

- [Input recording and replay](input-recording.md)
- [Display and filters](display.md)
- [Screenshots](screenshots.md)
- [Settings](settings.md)
- [Data folders](../reference/data-folders.md)
- [The native core](../development/core.md)
