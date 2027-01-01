# Audio

The core emulates the Xbox MCPX APU, its voice processor and the guest DSP
microcode. XGrid exposes the host sink, backend and output device; the
emulation itself is part of the core. The APU's mixed output is fed to the
selected backend through QEMU's audio mixer. The monitor's host audio stream
remains as a pacing clock and is muted whenever the backend voice opens; it is
only an audio fallback if that voice cannot open. On a host with no SDL
playback endpoint the selected QEMU backend still receives the APU mix: Null
discards it, WAV capture writes it to `audio.wav`, and the monitor paces from
its internal clock instead of failing the capture.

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

## 5.1 surround output

**Settings > Audio > 5.1 surround (Dolby Digital)** sends the APU's six
speaker channels (front left, front right, centre, LFE, back left, back right)
to a 5.1 host output instead of folding them to stereo. It is off by default.
The selected backend and endpoint must accept six channels; if the endpoint is
stereo the APU falls back to its own stereo fold and logs why. WAV capture
writes a six-channel `audio.wav` when this is on; video recordings remain 48 kHz
stereo.

Games normally mix six channels only when the console reports Dolby Digital
support, so enable **Dolby Digital (AC-3)** (and **Dolby Surround** output
mode) in the EEPROM profile as well. See [Settings](settings.md#console-profile).

The APU runs the GP/EP DSP frame under its own lock, so a heavy Dolby
Digital/surround microcode frame does not stall guest VP commands or
presentation. The default interpreter keeps that frame in real time; if a host
still cannot keep up on a particular title, **DSP JIT** is the faster optional
backend.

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
- On the primary core, **Auto**, **Core Audio**, **SDL**, **Null** and **WAV
  capture** use the system default and do not take a device. Core2's SDL
  backend accepts a device name (below).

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

With Core2 selected, **Auto**, **SDL**, **Null** and **WAV capture** are offered
from the manifest. `AUDIO` reports `sdl`; a backend change is stored and
applies on the next launch, while `AUDIO REOPEN` rebuilds the running SDL
output stream on the selected device (or the system default). If a Core2 run started without an output device and is draining silently, a
later `AUDIO REOPEN` or SDL device add/remove event opens the selected device
and stops the drain thread; a failed open leaves the drain pacing intact.
Changing **Volume limit** while a title runs applies live on both cores
(Core2 requires its manifest's `audio-volume` feature; otherwise it applies on
the next launch), and pause follows the normal playback `PAUSE` control.
**WAV capture** writes `audio.wav` in the Core2 data folder at
48 kHz, 16-bit PCM, as
stereo or six channels with **5.1 surround (Dolby Digital)**; the capture
replaces the speaker output. The Activity page reports Core2's SDL output ring
during a run: frequency, buffer frames and duration, callback period, queued
frames and underruns. **Output device** accepts an optional SDL playback device
name (empty uses the system default; an unknown device logs a warning and falls
back to the default). When the manifest lists `audio-reopen`, changing **Output
device** while a title runs switches the stream live, including clearing the
field back to the system default, and SDL device add/remove events reopen on
the selected device. **Voice workers** maps 1 to 16 workers to
xbased's voice-processor worker count through the `workers=` option (0 lets the
core choose).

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
period next to the buffer. Exclusive mode falls back to shared mode when the
endpoint rejects the format, disallows exclusive access or rejects the requested
buffer period; DirectSound, Null, WAV and the non-Windows backends keep their
existing buffers.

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

## Xbox Live Communicator (headset)

**Settings > Audio > Xbox Live Communicator (headset)** attaches the emulated
Xbox Live Communicator (USB `045e:0283`) to one controller expansion slot and
controls its audio:

| Setting | Meaning |
| --- | --- |
| **Controller slot** | **Not attached**, or Player 1-4 slot A or B. A slot holds either the headset or a memory card, never both. |
| **Microphone** | Capture the host's default recording device for the title's voice input. Off returns silence to the console. |
| **Microphone gain** | 0 to 200%; 100% is neutral. |
| **Earpiece** | Play the title's voice output through the host's default playback device. Off drops earpiece packets. |
| **Earpiece volume** | 0 to 200%; 100% is neutral. |

The headset appears on the selected controller's expansion port at the next
launch, so the console's own voice driver discovers it behind the controller
hub. Chihiro launches ignore the setting. The microphone and earpiece are
separate mono 16-bit host-audio streams; the title selects 8000, 11025, 16000,
22050 or 24000 Hz with the headset's vendor control request. XGrid delivers one
isochronous packet per 1 ms frame, fills short microphone reads with silence,
limits the microphone backlog to 100 ms and the earpiece queue to 200 ms, and
opens the host devices only when the title selects a rate or sends audio
traffic. A title that never uses voice does not hold the microphone.

The selected slot is written to `[input.peripherals.*]` as peripheral type `2`,
and the microphone/earpiece options are written to `[audio.xblc]`. If a memory
card is configured in the same slot, the launch is refused until one of them
moves.

The secondary xbased core (Core2) supports the Communicator only in Player 1
slot A. Its microphone and earpiece switches and 0-200% gains apply there too;
disabled parts leave the host device closed and enabled parts scale the mono
voice samples.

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
| **5.1 surround (Dolby Digital)** | off | Sends six speaker channels to a 5.1 host device; stereo devices receive the console's fold. |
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
| 5.1 is still stereo | Check **5.1 surround (Dolby Digital)** is on, the host endpoint is configured for 5.1/7.1, and the EEPROM profile enables AC-3/Dolby Surround. The core log says when it falls back to stereo. |
| DirectSound device is missing | Power off, open **Settings → Audio**, refresh the device list and pick an attached device, or use **System default**. |
| Backend refused at launch | The core build did not compile that backend. Pick one from the Settings list; it is read from the core's report. |
| WAV file is empty | The guest produced no audio yet, or the DSP did not run. Check the Activity log and the core log. |
| Audio after loading a state | A save state restores the audio device state; wait a moment for the core to run. |
| Headset microphone is silent | Check **Microphone** is on, gain is above 0%, the host default recording device works and the title's voice feature is enabled; save the setting and relaunch. |
| Headset earpiece is silent | Check **Earpiece** is on, volume is above 0% and the host default playback device works; save the setting and relaunch. |
| Headset cannot attach | A memory card may already occupy that slot; choose another slot or eject the card. The change applies on the next launch. |
| Chihiro game is silent | Some upstream xemu Chihiro effects are still incomplete; the Xbox audio path is unaffected, and headless WAV capture still receives the APU mix without a host playback endpoint. |

The core's own log (`<data>/xemu/xgrid.log`) contains audio backend errors. See
[Logs and diagnostics](diagnostics.md).
