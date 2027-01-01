# Audio

The core emulates the MCPX APU, voice processor and guest DSP. XGrid exposes the
host sink, backend and output device. The APU mix feeds the selected QEMU
backend; the monitor's host audio stream is a muted pacing clock when that voice
opens and an audio fallback only if it cannot. Without a host playback endpoint,
a selected Null or WAV backend still receives the mix: WAV captures
`audio.wav` and the monitor paces from its internal clock.

## Backends

The list is read from the core, so an uncompiled backend is not offered.

| Backend | Platform |
| --- | --- |
| Auto (recommended) | all |
| WASAPI | Windows |
| DirectSound | Windows |
| Core Audio | macOS |
| PulseAudio, ALSA, JACK, PipeWire, OSS, sndio | Linux/BSD |
| SDL | builds that compile it |
| Null (no output) | all |
| WAV capture | all |

With Core2 selected, Auto, SDL, Null and WAV capture are offered from the
manifest; `AUDIO` reports `sdl`, a backend change is stored for the next launch,
and `AUDIO REOPEN` rebuilds the SDL stream on the selected device (or the system
default) with the current volume and normal `PAUSE` control; **Volume limit**
changes apply live on both cores (Core2 requires `audio-volume`). WAV capture writes
`<data>/xemu/audio.wav` at 48 kHz 16-bit stereo, or six channels when **5.1
surround (Dolby Digital)** is on, instead of playing to speakers. **Output
device** takes an optional SDL playback device name (empty uses the system
default; a missing device falls back to it). When the manifest lists
`audio-reopen`, changing **Output device** while a title runs switches the SDL
stream live, including clearing it back to the system default, and SDL device
add/remove events reopen on the selected device; a run that started without an
output device and is draining silently switches to a stream when a device
becomes available. **Voice workers** maps 1 to 16
workers to xbased's voice-processor `workers=` option; 0 lets the core choose.

Null discards host audio; headless runs use it automatically. WAV capture writes
`<data>/xemu/audio.wav`. Neither leaks through the APU monitor's host stream,
which is a muted pacing clock while the QEMU voice is active. With **5.1
surround (Dolby Digital)** on, the six-channel APU mix goes to a 5.1 host
endpoint (and WAV capture writes six channels); a stereo device receives the
console's stereo fold. Video recordings remain stereo.

## Output device

- DirectSound lists playback devices with **Refresh**. A missing device falls
  back to the system default with a warning.
- WASAPI lists the active render endpoints with **Refresh**. A missing endpoint
  falls back to the system default; with no endpoint at all, audio is discarded
  with one warning and the console still runs. Endpoint removal and default
  changes reopen the device automatically; the Activity page shows the mode
  (shared, exclusive or silent), frequency, buffer frames and duration,
  negotiated engine period, queued frames and underrun count. The shared endpoint
  defaults to 50 ms and quiet passages are
  filled with silence, so a guest that briefly stalls does not drain the output.
  A 10 or 20 ms shared-mode latency uses the Windows low-latency engine when the
  endpoint supports it and otherwise falls back to 50 ms. Exclusive mode falls
  back to shared mode when the endpoint rejects the format, disallows exclusive
  access or rejects the requested buffer period. The engine event gates a refill
  while the buffer is more than half full; the APU timer is the safety net.
- PulseAudio, PipeWire, ALSA, OSS, sndio and JACK accept an optional device or
  server name.
- On the primary core, Auto, Core Audio, SDL, Null and WAV use the system
  default. Core2's SDL backend takes a device name (above).

With Core2 selected, the Activity page reports the SDL output ring's frequency,
buffer frames and duration, callback period, queued frames and underrun count
while a game runs.

The device name cannot contain a comma.

## In-game custom soundtracks

Games with built-in custom-soundtrack support read `E:\TDATA\FFFE0000\MUSIC`
(`ST.DB` and WMA songs). **Hard drive > Import music...** builds them from a
host music folder and converts other formats with ffmpeg; see
[Hard drive](Hard-Drive).

## Xbox Live Communicator (headset)

**Settings > Audio > Xbox Live Communicator (headset)** attaches the emulated
headset to one controller expansion slot (Player 1-4 slot A or B). A slot holds
either the headset or a memory card, never both. The change applies on the next
launch; Chihiro launches ignore it.

| Setting | Meaning |
| --- | --- |
| **Microphone** | Capture the host's default recording device; off returns silence. |
| **Microphone gain** | 0 to 200%; 100% is neutral. |
| **Earpiece** | Play the title's voice output through the default playback device; off drops earpiece packets. |
| **Earpiece volume** | 0 to 200%; 100% is neutral. |

The title sets 8, 11.025, 16, 22.05 or 24 kHz with the headset's vendor request.
The core delivers one mono 16-bit packet per 1 ms frame, pads short microphone
reads with silence, trims a 100 ms microphone backlog and a 200 ms earpiece
queue, and opens the host devices only when the title uses voice. The settings
are written to `[input.peripherals.*]` (type `2`) and `[audio.xblc]`.

The secondary xbased core (Core2) supports the Communicator only in Player 1
slot A; its microphone/earpiece switches and 0-200% gains also apply there,
leaving disabled host devices closed and scaling enabled mono voice samples.

## DSP and mixing

| Setting | Default | Meaning |
| --- | --- | --- |
| Guest DSP | on | Runs the APU microcode. Required for game audio. |
| DSP JIT | off | Optional native-code backend; the default interpreter keeps the GP/EP frame real time. |
| HRTF | on | Head-related filtering for 3D voices. |
| 5.1 surround (Dolby Digital) | off | Sends six speaker channels to a 5.1 host device; stereo devices receive the console's fold. Games also need Dolby Digital enabled in the EEPROM profile. |
| Volume limit | 1.0 | Caps mixed output. |
| Voice workers | 0 | Voice-processor workers; 0 = auto. |
| Shared-mode latency | 50 ms | WASAPI period: 10 or 20 ms uses the low-latency engine when supported; 50 ms is the stable default. |

The APU runs the GP/EP DSP frame under its own lock, so heavy Dolby
Digital/surround microcode does not stall guest VP commands or presentation;
the default interpreter keeps that frame real time, and DSP JIT remains optional
for slower hosts.

## Troubleshooting

- No sound: backend not Null, Guest DSP on, output device working.
- Crackling: lower resolution scale, close background work, try another backend.
- 5.1 is still stereo: check **5.1 surround (Dolby Digital)** is on, the host endpoint is configured for 5.1/7.1, and the EEPROM profile enables AC-3/Dolby Surround. The core log says when it falls back to stereo.
- Empty WAV: guest produced no audio, or DSP is off.
- Headset silent: check the microphone/earpiece toggles and gain, the host default audio devices, and save then relaunch.
- Headset cannot attach: the slot already holds a memory card; choose another slot or eject the card.
- Chihiro game silent: some upstream xemu Chihiro effects are still incomplete; WAV capture still receives the APU mix.

Full guide: [Audio](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/audio.md).
