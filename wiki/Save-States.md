# Save states

XGrid exposes save states as four quick slots per title through the selected
emulation core. Both cores wrap the core's own machine-state payload in the
same **versioned XGrid snapshot container** (version 1: zlib compression and a
SHA-256 integrity hash of the uncompressed payload).

- The **primary core** uses xemu/QEMU snapshots, with the VM-state stream in
  the versioned container. Xbox snapshots live in the qcow2 HDD image, or in
  `xbox_snapshots.qcow2` when the HDD is raw or read-only; Chihiro snapshots
  live in `chihiro_snapshots.qcow2`.
- **Core2** (xbased) writes its native `<snapshot-name>.hxs` files under
  `<data>/xemu/savestates/`, also in the versioned container. Core2 and
  primary-core states are not interchangeable; the shell rejects a cross-core
  load.

Loading verifies the container sizes and SHA-256 before restoring the machine
and reports a damaged state in Activity instead of applying it. States written
by earlier builds as raw, uncompressed payloads remain loadable; compression
shrinks the stored footprint, while the manager shows the stored container size
(the 64-byte header plus the compressed payload on the primary core; the
compressed `.hxs` file size on Core2).

A snapshot is not a game save. In-game saves live on the HDD or a memory unit;
see [Memory cards and save data](Memory-Cards) for browsing and exporting
memory-unit saves.

## Requirements

- **A core with save-state control.** The core runs in its own process and the
  shell uses the local control channel, so the same controls work on Windows,
  Linux and macOS.
- A running console for saving; loading or booting also needs the matching title
  in the library.
- A writable HDD image. A raw or read-only HDD gets `xbox_snapshots.qcow2`; a
  Chihiro launch gets its own store.

The shell reaches the snapshot store through the core's control channel; if the
channel cannot start, the save-state controls report that they are unavailable.

## Slots

Each known title gets its own quick slots, so saving one game never overwrites
another game's slot. For title `4D530002`:

| Slot | Name |
| --- | --- |
| 1 | `xgrid-slot-4D530002-1` |
| 2 | `xgrid-slot-4D530002-2` |
| 3 | `xgrid-slot-4D530002-3` |
| 4 | `xgrid-slot-4D530002-4` |

The dashboard and a disc whose title id is not known yet use the legacy global
names `xgrid-slot-1` to `xgrid-slot-4`. Those names remain loadable and
deletable. A per-title load prefers the title's slot and falls back to the
legacy global slot when the title's slot does not exist.

**F6** saves to the selected slot, **F7** loads it. The Emulation menu and game
view buttons do the same. Requests run one at a time on the core's main loop;
loading rebuilds the display surfaces and resumes the picture without restarting
the core. While a request runs, the status bar and **Save states** page show an
indeterminate progress bar with elapsed seconds, and a save briefly stops the
guest while the core writes and flushes the snapshot. Steady writes measured
about 0.2-0.6 s for a 64 MB guest on the test host; the first cold write took
about 2.3 s. Snapshot writing remains synchronous because a consistent snapshot
requires the stopped machine.

## Save-state manager

The **Save states** page groups snapshots by title. Each row shows the label,
slot, title id, VM-state size, save time, core version, snapshot name and a
preview. Actions are **Load**, **Save here**, **Rename** and **Delete**; **Open
folder** shows the sidecar and previews. The automatic session state appears in
its own read-only card.

The versioned sidecar is `<data>/xemu/xgrid-slots.json`. It records the snapshot
name, title, title id, store fingerprint and path, core version/build, save time,
VM-state size, preview path and user label. A load checks the sidecar and
explains a title, store or core mismatch instead of loading blindly. A corrupt
sidecar is preserved as `xemu/xgrid-slots.corrupt.json`; the next save writes a
fresh one. Snapshots written before the sidecar existed remain loadable as legacy
states.

After a slot save completes, the core captures one screenshot and the shell
copies the completed PNG to `<data>/xemu/save-state-previews/`. The temporary
capture is removed from the Screenshots folder, which stays for player F8
captures. The preview folder is bounded to 64 files and 64 MiB and removes
unreferenced or oldest previews first. The shell never receives or redraws a
live frame.

## Boot with a save state

The library context menu offers **Boot with last save state** and **Choose save
state…**. XGrid boots the title normally, waits for the guest's early boot
(about 12 seconds), then validates the sidecar against the running core's
version, build and store before loading.

## Automatic session state

Enable **Save state before power off** to write the automatic session snapshot
on Power off, Stop or window close. Enable **Resume the saved session** to
restore it when Power On / Off starts the dashboard. **Autosave when paused**
writes the same snapshot on pause; **Autosave interval** writes it every 1 to
120 minutes while the console runs (**Off** disables the timer). The snapshot
rotates between `xgrid-session` and `xgrid-session-backup`, and the sidecar
records the current generation.

- Launching a game from the Library starts it fresh unless you chose Boot with
  last save state or Choose save state.
- The console finishes early boot first, so the dashboard may appear for about
  12 seconds before the snapshot restores.
- Each save writes the inactive generation and records the current one in
  `xemu/xgrid-session.json`, so an interrupted save never replaces the last good
  snapshot.
- A successful resume deletes both generations and the sidecar, so the same old
  state is never restored twice. The next stop writes a fresh snapshot when
  **Save state before power off** is enabled.
- A missing or unreadable snapshot falls back to a normal boot. Without a
  sidecar, XGrid resumes `xgrid-session` when present, otherwise the backup.
- Autosaves log to Activity without a toast. A stop waits for an in-flight
  automatic save before powering off.
- `xemu/xgrid-session.json` records the core build and source commit, title,
  disc, HDD, current generation and save time. A build, title or HDD mismatch
  skips automatic resume with an Activity warning; the snapshot stays for a
  later launch with a matching configuration.

## Core2 (xbased)

Core2 stores its states in `<data>/xemu/savestates/` and advertises the
`save-states` feature in its `xgrid-core.json` manifest. Saving captures the
running xbased machine on a worker thread while the `Console2` window keeps
presenting. Loading checks the state against the current disc and memory size,
then restarts the Core2 run from the saved state; the picture and window stay
up, and an incompatible state is refused with the reason in Activity without
stopping the current game. Loading while paused starts the restored run paused,
and repeated loads produce the same paused state for TAS replays. Dashboard
states reload with the empty tray (or the live-inserted disc), and guest
relaunches or returns to the dashboard keep the cache drives and memory-card
working folder across the next boot (manifest feature `dashboard`, patch 0038).
The slot sidecar's store fingerprint and core id keep Core2 states and
primary-core snapshots apart.

## Caveats

- Load with the same HDD image (or netboot `.bin`) and core version and source
  commit that wrote the state. For Core2, load with the same disc image, memory
  size and Core2 build; after a live disc swap the inserted disc is the current
  one.
- Snapshots are not portable between different emulator implementations or core
  versions. A primary-core snapshot cannot load in Core2, and a Core2 state
  cannot load in the primary core.
- **Delete State** removes a slot permanently.
- Chihiro save states are rejected while a cabinet link is active. Core2 does
  not accept Chihiro launches.
- Active [Memory and cheats](Memory-Cheats) freeze toggles stay enabled after
  a successful load: polling pauses for the save-state operation and then
  immediately re-writes the frozen bytes over the restored RAM.

## If save states are disabled

Check **Activity** for the core control-channel error. The core needs a matching
build that opens the loopback channel; a blocked port or an older core makes the
controls report that save states are unavailable.

Full guide: [Save states](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/save-states.md).
