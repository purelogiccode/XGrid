# Video recording

XGrid records the console picture **inside the core**. On a build with x264 the
core encodes H.264 or AV1 and writes a standard MP4 file, using a runtime-probed
hardware encoder (NVENC, AMF, QSV or VideoToolbox) when available and falling
back to x264; a build without x264 falls back to MJPEG AVI. The shell only
chooses the name and settings, and drives the core through its local control
channel. The render thread submits each sample to a persistent GPU capture ring
without waiting for the readback or allocating a CPU frame; a core worker waits
for the slot, encodes the frame and writes the container. If the encoder falls
behind, the newest frame is dropped and `STATS` reports the queue depth and
dropped count.

## Shortcuts

| Key | Action |
| --- | --- |
| `F9` | Start or stop recording |
| **View > Record Video** | Same as `F9` |
| **File / View > Open Recordings Folder** | Show the video folder |

The toolbar **Record** button changes to **Stop** while recording.

The secondary xbased core (Core2) also records: it captures its game picture as
MJPEG AVI 1.0 with 48 kHz stereo PCM audio through the same `RECORD` commands,
and its manifest advertises `recording`. Its AVI header rate follows the
measured capture duration, so slower captures still play at real-time speed and
stay aligned with the audio. The Core2 recording settings offer MJPEG AVI and
keep the frame-rate and quality controls; Record, F9 and the recordings folder
work the same way. Core2 input recording, TAS studio and `FRAME HASH` are
separate supported features.

## Headless proof recordings

`XGrid.Cli record` uses the same core recorder without opening the shell or a
visible game window. A batch records one proof video per title with scripted
input and core-written screenshots, then writes `proofs.md` with a title table
that links each video and records the core, encoder and duration, plus
`report.json`, `report.html`, an optional `youtube.json` link mapping and
`youtube-metadata.json` with one plain-text description per video for the
`XGrid` YouTube playlist. The built-in scenario records 3-minute videos at
30 fps, one title at a time, so heavier titles keep the full duration; the JSON
report records each recording's core flavor, executable name, path, version,
measured guest FPS and frame count. The generated descriptions list the
core, measured FPS, XGrid version, video renderer configuration and resolution.
See [Headless and command line](Headless#gameplay-proof-recordings)
for options and output layout.

## Settings

Settings are under **Settings > Graphics > Video recording**:

| Option | Default | Range |
| --- | --- | --- |
| Frame rate | 60 fps | 1-120 |
| Video quality | 80 | 1-100 |
| Hardware encoder | Automatic (hardware first) | Automatic, Hardware, Software (x264), NVENC, AMF, QSV, VideoToolbox, AV1 |

## Files

Videos are written to `<data>/recordings/`:

- `recording-YYYYMMDD-HHMMSS.mp4`

Builds without x264 and Core2 use `.avi` instead. A file is finalized when you stop, power
off, close the game or close XGrid. MP4 uses 64-bit chunk offsets and is not
limited by the AVI 1.0 4 GiB boundary; the AVI fallback stops cleanly at that
limit. Recordings include the core's APU mix as 48 kHz stereo PCM: a `sowt`
PCM track in MP4 and an `auds` PCM stream in AVI. FFmpeg, mpv and VLC read both.
Captured audio is resampled to the video duration when the host runs slower
than wall-clock time, so the tracks stay aligned.

The hardware probe loads the host's vendor runtime at run time and never bundles
it. The **Hardware encoder** setting sends the selected preference to the core,
and the Activity log reports the active backend when recording starts. Scripts
can choose a backend with the optional `RECORD START` encoder token (`auto`,
`hardware`, `software`/`x264`, `nvenc`, `amf`, `qsv`, `videotoolbox`, `av1`) and
read the active name from `RECORD ENCODER`. On an HDR host, captures
use the SDR tone-mapped display image, so both hardware and software encoders
receive SDR frames.

Input recording is a separate core feature; see
[Input recording and replay](Input-Recording).

See the full guide:
[Video recording](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/recording.md).
