# Audio

The core emulates the MCPX APU, voice processor and guest DSP. XGrid exposes the
host sink, backend and output device. The APU mix feeds the selected QEMU
backend; the monitor's host audio stream is a muted pacing clock when that voice
opens and an audio fallback only if it cannot.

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

Null discards host audio; headless runs use it automatically. WAV capture writes
`<data>/xemu/audio.wav`. Neither leaks through the APU monitor's host stream,
which is a muted pacing clock while the QEMU voice is active.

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
  endpoint supports it and otherwise falls back to 50 ms. The engine event gates
  a refill while the buffer is more than half full; the APU timer is the safety
  net.
- PulseAudio, PipeWire, ALSA, OSS, sndio and JACK accept an optional device or
  server name.
- Auto, Core Audio, SDL, Null and WAV use the system default.

The device name cannot contain a comma.

## In-game custom soundtracks

Games with built-in custom-soundtrack support read `E:\TDATA\FFFE0000\MUSIC`
(`ST.DB` and WMA songs). **Hard drive > Import music...** builds them from a
host music folder and converts other formats with ffmpeg; see
[Hard drive](Hard-Drive).

## DSP and mixing

| Setting | Default | Meaning |
| --- | --- | --- |
| Guest DSP | on | Runs the APU microcode. Required for game audio. |
| DSP JIT | off | Native code generation for the DSP. |
| HRTF | on | Head-related filtering for 3D voices. |
| Volume limit | 1.0 | Caps mixed output. |
| Voice workers | 0 | Voice-processor workers; 0 = auto. |
| Shared-mode latency | 50 ms | WASAPI period: 10 or 20 ms uses the low-latency engine when supported; 50 ms is the stable default. |

## Troubleshooting

- No sound: backend not Null, Guest DSP on, output device working.
- Crackling: lower resolution scale, close background work, try another backend.
- Empty WAV: guest produced no audio, or DSP is off.
- Chihiro game silent: known upstream xemu Chihiro limitation.

Full guide: [Audio](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/audio.md).
