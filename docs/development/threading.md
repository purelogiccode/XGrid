# Core thread contract

The core is one process with a small fixed set of threads. A boundary may only
touch state it owns; everything else goes through a command, the event ring or
a queued bottom half.

| Thread | Owns | May touch |
| --- | --- | --- |
| Shell UI (Avalonia) | windows, menus, overlays, input mapping | the loopback control channel (`EVENTS`, `STATS`, playback, snapshot, disc and memory commands); never the machine or a frame |
| Core display loop (`xemu_run` caller) | the SDL window, the GL context, presentation pacing, the frame sink | the published frame surface, screenshots, the display sink; acquires the BQL before machine calls |
| QEMU main (`qemu_main`) | TCG, the BQL, the FIFO, NV2A, the renderer, snapshots and disc changes after handoff | machine state under the BQL |
| Loopback control (`xgrid-control`) | one socket and its line parser | `xgrid_command_dispatch`, which queues `MAIN` work or calls thread-safe handlers |
| HTTP listener (`xgrid-http`) | one request socket per connection | `xgrid_control_execute_line`, which uses the same dispatcher and `MAIN` handoff |
| Event producers | their own message buffer | `xgrid_event_emit` / `xgrid_event_log`; the ring has its own lock |
| Media worker (`xgrid-media`) | one request queue and its own image file handles | the direct media readers and `MEDIA_PROGRESS` / `MEDIA_TIMEOUT` events; never the guest block graph or machine state |
| Audio backend | host audio device | the QEMU mixer / APU path; no shell state |

## Rules

1. **The BQL is the machine lock.** Anything that reads or writes `NV2AState`,
   the block layer, the FIFO or QEMU run state must run on the QEMU main
   thread with the BQL held. Snapshots, disc changes, pause/step and screenshot
   capture queue a bottom half or frame hook and assert `bql_locked()` where the
   machine state is touched.
2. **The display loop never owns the machine.** It asks for the latest frame
   through `nv2a_get_framebuffer_surface`, which kicks the FIFO and waits for
   the sync; it then hands the surface to the sink. It never walks the surface
   cache or calls the renderer directly. A renderer switch claims the
   framebuffer before checking the switch phase, and the switch parks the CPU
   only after that claim and the frame mailbox are released, so the display
   loop can finish a present while the old backend is still alive.
3. **The shell never owns a frame.** The sink and the event callback are
   core-internal. The shell sees commands, events and its own window.
4. **Events may be emitted from any core thread.** The ring copies the fixed
   event under its lock; the optional in-process callback runs on the emitting
   thread and must not block or re-enter the emitter.
5. **The control and HTTP channels may run handlers on their own threads.**
   Handlers that need the machine use the dispatcher's `MAIN` handoff; a socket
   thread must not take the BQL itself.
6. **One machine per process.** `xgrid_context_claim_machine()` is permanent;
   a second start returns a policy error and emits `code: 9`.

## Boundaries

- `xgrid_command_registry_dispatch`: control/HTTP thread; validation and
  `CALLER` handlers inline, `MAIN` handlers queued as a bottom half and waited
  on.
- Media worker: one thread; owns the request queue and one private reader per
  request. It never takes the BQL and never opens a guest block device.
- `xemu_run`: process main thread; creates the QEMU main thread and returns
  once the display is ready.
- `nv2a_get_framebuffer_surface`: display loop; kicks, waits and copies the
  published surface, never the machine state. A renderer switch requested while
  a surface is held stays in `REQUESTED` until the display loop releases the
  frame.
- The renderer switch: pfifo thread; `REQUESTED` waits for the display loop's
  frame claim and the mailbox, `STARTED` queues the CPU park only after that,
  and `CPU_WAITING` flushes the old backend, discards its published frame and
  initializes the new one.
- `xgrid_event_emit`: any thread; fixed-width copy under the event lock.
- Snapshot/disc/XMU bottom halves: QEMU main thread; `bql_locked()` is
  asserted.
- The GL sink: display loop only; the GL context is current there.

## Adding a thread

Add it to this table, name its lock, and state which existing boundary it uses.
A new shared object needs an owner and a lock before it needs a new thread. No
new per-frame path through the shell is allowed.
