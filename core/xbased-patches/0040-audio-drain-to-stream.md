# 0040 - Switch a draining audio run to an output stream on reopen

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/dev/apu/out.c`
- Host integration: `core/xgrid2/xgrid_main.c` (SDL device add/remove events and
  `AUDIO REOPEN` already call `nc_audio_reopen()`)
- Reason: Core2's `nc_audio_reopen()` from patch 0039 refused while a live run
  had no stream and was draining instead. On a host with no audio endpoint at
  launch, or with a missing named device, plugging in a device or selecting
  one later could not start sound until the next launch, even though the SDL
  device add/remove handler called reopen.

## Change

- `apu_out_stop` now performs its drain-thread stop/join and stream pause/clear
  under `g_out.mu`.
- `apu_out_open` publishes live state, starts the drain thread (when no stream
  opens) or resumes/configures an existing stream under the same lock, so a
  concurrent reopen cannot race the run's stream/drain state.
- `nc_audio_reopen()` accepts a live draining run: it tries to open the selected
  (or default) device first and, only on success, joins the drain thread and
  switches to the new stream. A failed open leaves the drain thread and current
  audio pacing untouched.

No saved-state or guest-visible audio format is changed.
