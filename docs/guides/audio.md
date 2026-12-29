# Audio

The core emulates the Xbox MCPX APU, its voice processor and the guest DSP
microcode. XGrid exposes the host sink, backend and output device; the
emulation itself is part of the core. The APU's mixed output is fed to the
selected backend through QEMU's audio mixer. The monitor's host audio stream
remains as a pacing clock and is muted whenever the backend voice opens; it is
only an audio fallback if that voice cannot open.

## Host audio backends

The settings list is read from the core's own audio driver report, so a backend
the binary did not compile is never offered.

| Backend | Platform | Behavior |
| --- | --- | --- |
| **Auto (recommended)** | all | Let the core use its first compiled backend. On Windows this is WASAPI. |
| **WASAPI** | Windows | Use the Windows Audio Session API in shared mode and list render endpoints. |
| **DirectSound** | Windows | Use DirectSound explicitly. |
| **Core Audio** | macOS | Use Core Audio explicitly. |
| **PulseAudio** | Linux/BSD | Use PulseAudio. |
| **ALSA** | Linux | Use ALSA. |
| **JACK** | Linux/BSD | Use a JACK server. |
| **PipeWire** | Linux | Use PipeWire. |
| **OSS** | Linux/BSD | Use OSS. |
| **sndio** | Linux/BSD | Use sndio. |
| **SDL** | builds that compile it | Use SDL audio. |
| **Null (no output)** | all | Discard host audio. The guest still runs. |
| **WAV capture** | all | Write the mixed output to `audio.wav` in the core working directory. |

WAV capture is useful for diagnostics and content capture. It is not a
replacement for live audio.

## Output device

The device row depends on the backend:

- **DirectSound** lists the host's playback devices with a **Refresh** button.
  **System default** follows Windows. The setting stores the device GUID; if the
  device is unplugged before launch, XGrid logs a warning and falls back to the
  system default instead of failing the core.
- **PulseAudio**, **PipeWire**, **ALSA**, **OSS**, **sndio** and **JACK** accept
  an optional backend-specific device or server name. Empty uses the system
  default.
- **WASAPI** lists the active render endpoints with a **Refresh** button.
  **System default** follows Windows. The setting stores the endpoint ID; a
  missing endpoint falls back to the default with a warning.
- **Auto**, **Core Audio**, **SDL**, **Null** and **WAV capture** use the system
  default and do not take a device.

On a Windows host with no active render endpoint, WASAPI logs one warning and
discards host audio instead of failing the launch. The guest still runs. WASAPI
also watches endpoint changes: if the selected device is removed or the default
changes, it reopens the endpoint (or the system default) and keeps the voice
alive. The Activity page shows the WASAPI mode (shared, exclusive or silent),
frequency, buffer frames and duration, negotiated engine period, queued frames
and underrun count while a game runs; the core log records the endpoint.

A backend or device change is sent to the running core through the `AUDIO`
command, which records it for the next launch: QEMU builds one audio backend at
startup and the APU voices stay attached to it. On WASAPI the shell also asks the
core to reopen the current endpoint, so a device that moved or reappeared is
picked up without restarting the console. The shell log states that the new
backend applies on the next launch.

The shared WASAPI endpoint defaults to a 50 ms buffer. A TCG guest can briefly
hold the main loop, and the previous 20 ms buffer drained before the next mix
tick; 50 ms absorbs those stalls without menu sounds feeling late. Quiet
passages are filled with silence so the endpoint never runs dry between APU
frames. The core log counts a real underrun (buffer empty after the first fill)
and reports it in the statistics; the soak below requires zero over ten minutes.

**Settings → Audio → Shared-mode latency** offers 10, 20 and 50 ms. The 10 and
20 ms choices ask the endpoint for that engine period through
`IAudioClient3::InitializeSharedAudioStream` with the event callback. At 10 ms
the shell also asks the core for a 5 ms mixer timer, so each period gets two
refills. The endpoint event gates a refill while the buffer is more than half
full; the APU audio timer remains the safety net for a missed signal. When the
endpoint or Windows version does not support the low-latency stream, the core
logs the reason once and falls back to the 50 ms `IAudioClient` buffer, so the
setting cannot make audio fail. The Activity page shows the negotiated engine
period next to the buffer. Exclusive mode, DirectSound, Null, WAV and the
non-Windows backends keep their existing buffers.

**Null (no output)** and **WAV capture** keep the APU mix out of the host
speakers; WAV capture writes it to `audio.wav`. Neither leaks through the APU
monitor's host stream.

The device name cannot contain a comma; QEMU uses commas to separate audio
options.

## In-game custom soundtracks

Games with built-in custom-soundtrack support read the console's `MUSIC`
folder (`E:\TDATA\FFFE0000\MUSIC\ST.DB` and its WMA song files). Use **Hard
drive > Import music...** to build those files from a host music folder,
optionally converting MP3/WAV/FLAC and other formats with ffmpeg. See
[Hard drive](hdd-manager.md) for the supported inputs and limits.

## Null sink and headless runs

**Null (no output)** is QEMU's null sink. It decodes and mixes the guest audio
but discards it, so the console runs at full speed without an output device.
Headless `--headless` / `--benchmark` runs select the null sink automatically
unless `--audio` explicitly selects another backend.

## DSP and mixing

| Setting | Default | Meaning |
| --- | --- | --- |
| **Guest DSP** | on | Runs the APU GP/EP microcode. Required for game audio. |
| **DSP JIT** | off | Native code generation for the DSP. Off keeps the interpreter. |
| **HRTF** | on | Head-related filtering for 3D voices. |
| **Volume limit** | 1.0 | Caps the mixed output. |
| **Voice workers** | 0 | Voice-processor worker count; 0 = auto. |

If audio is silent, first confirm **Guest DSP** is on.

## Where the WAV file goes

```text
<data>/xemu/audio.wav
```

The file is created when the core starts with the WAV backend. The core uses
`<data>/xemu/` as its working directory.

## Troubleshooting

| Problem | Check |
| --- | --- |
| No sound at all | Backend is not **Null**; **Guest DSP** is on; system output device works. |
| Sound in menus but not in game | The title may not initialize audio yet, or compatibility is incomplete. |
| Crackling or stutter | Host CPU load; lower resolution scale, close background work, try another backend. |
| DirectSound device is missing | Power off, open **Settings → Audio**, refresh the device list and pick an attached device, or use **System default**. |
| Backend refused at launch | The core build did not compile that backend. Pick one from the Settings list; it is read from the core's report. |
| WAV file is empty | The guest produced no audio yet, or the DSP did not run. Check the Activity log and the core log. |
| Audio after loading a state | A save state restores the audio device state; wait a moment for the core to run. |
| Chihiro game is silent | Known upstream xemu Chihiro limitation; the Xbox audio path is unaffected. |

The core's own log (`<data>/xemu/xgrid.log`) contains audio backend errors. See
[Logs and diagnostics](diagnostics.md).
