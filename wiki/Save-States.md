# Save states

XGrid exposes xemu/QEMU snapshots as four named slots. There is no private XGrid
snapshot format. Xbox snapshots live in the qcow2 HDD image, or in
`xbox_snapshots.qcow2` when the HDD is raw or read-only; Chihiro snapshots live
in `chihiro_snapshots.qcow2`.

A snapshot is not a game save. In-game saves live on the HDD or a memory unit;
see [Memory cards and save data](Memory-Cards) for browsing and exporting
memory-unit saves.

## Requirements

- **A core with save-state control.** In-process hosting uses the ABI directly;
  a separate process uses the local control channel, so the same controls work
  on Windows, Linux and macOS.
- A running console.
- A writable HDD image. A raw or read-only HDD gets `xbox_snapshots.qcow2`; a
  Chihiro launch gets its own store.

A separate process reaches the same snapshot store through the control channel;
if the channel cannot start, the save-state controls report that they are
unavailable.

## Slots

| Slot | Name |
| --- | --- |
| 1 | `xgrid-slot-1` |
| 2 | `xgrid-slot-2` |
| 3 | `xgrid-slot-3` |
| 4 | `xgrid-slot-4` |

**F6** saves to the selected slot, **F7** loads it. The Emulation menu and game
view buttons do the same. Requests run one at a time on the core's main loop;
loading rebuilds the display surfaces and resumes the picture without restarting
the core.

## Automatic session state

Enable **Save state before power off** to write the automatic session snapshot
on Power off, Stop or window close. Enable **Resume the saved session** to
restore it when Power On / Off starts the dashboard. **Autosave when paused**
writes the same snapshot on pause; **Autosave interval** writes it every 1 to
120 minutes while the console runs (**Off** disables the timer). The snapshot
rotates between `xgrid-session` and `xgrid-session-backup`, and the sidecar
records the current generation.

- Launching a game from the Library starts it fresh.
- The console finishes early boot first, so the dashboard may appear for about
  12 seconds before the snapshot restores.
- The automatic state rotates between `xgrid-session` and
  `xgrid-session-backup`: each save writes the inactive generation and records
  the current one in the sidecar, so an interrupted save never replaces the last
  good snapshot.
- A successful resume deletes both generations and the sidecar, so the same old
  state is never restored twice. The next stop writes a fresh snapshot when
  **Save state before power off** is enabled.
- A missing or unreadable snapshot falls back to a normal boot. Without a
  sidecar, XGrid resumes `xgrid-session` when present, otherwise the backup.
- Autosaves log to Activity without a toast. A stop waits for an in-flight
  automatic save before powering off.
- `xemu/xgrid-session.json` records the core build, title, disc, HDD, current
  generation and save time. A build, title or HDD mismatch skips automatic
  resume with an Activity warning; the snapshot stays for a later launch with a
  matching configuration.

## Caveats

- Load with the same HDD image (or netboot `.bin`) and core version that wrote
  the state.
- Snapshots are not portable between different emulator implementations or core
  versions.
- **Delete State** removes a slot permanently.
- Chihiro save states are rejected while a cabinet link is active.

## If save states are disabled

Check **Activity** for the core control-channel error. In-process hosting needs
`xgrid_core.dll` beside the core executable. A separate process needs a
matching core build that opens the loopback channel; a blocked port or an older
core makes the controls report that save states are unavailable.

Full guide: [Save states](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/save-states.md).
