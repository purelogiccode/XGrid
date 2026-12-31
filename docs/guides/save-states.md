# Save states

XGrid exposes save states as four quick slots per title through the selected
emulation core. The core's own serializer still produces the machine state;
both cores wrap that payload in the same **versioned XGrid snapshot container**
(version 1: zlib compression plus a SHA-256 hash of the uncompressed payload).

- The **primary core** (xemu lineage) uses **xemu/QEMU snapshots** inside its
  snapshot store, with the VM-state stream stored in the versioned container.
  An Xbox uses its qcow2 hard-disk image, or `xbox_snapshots.qcow2` when the
  HDD is raw or read-only; a Sega Chihiro uses a dedicated qcow2 file.
- **Core2** (xbased) uses xbased's native state files under
  `<data>/xemu/savestates/`, one `<snapshot-name>.hxs` file per state, also in
  the versioned container. Core2 states and primary-core snapshots are not
  interchangeable; the shell rejects a cross-core load with the sidecar's core
  id check.

Loading verifies the container's stored and uncompressed sizes and SHA-256
before restoring the machine, and reports a damaged state in Activity instead
of applying it. States written by earlier builds as raw, uncompressed payloads
remain loadable; states written by this build require a core that understands
the versioned container.

> A snapshot is not a game save. In-game saves live on the HDD or a memory unit;
> see [Memory cards and save data](memory-cards.md) for browsing and exporting
> memory-unit saves.

## Requirements

- **A core with save-state control.** The separate process queues the request
  through the local control channel. If the channel cannot start (an older core
  or a blocked port), the menu reports that save states are unavailable. Core2
  advertises save states through the `save-states` feature in its
  `xgrid-core.json` manifest.
- A running console for saving; loading or booting also needs the matching
  title in the library.
- Primary core only: a writable HDD image for Xbox. A raw or read-only HDD gets
  a dedicated `xbox_snapshots.qcow2` store automatically; a qcow2 HDD keeps the
  snapshots inside the image. Chihiro uses its own snapshot store. Core2 saves
  state files in `<data>/xemu/savestates/` and does not use a qcow2 store.

## Per-title slots

Each known title gets its own slots, so saving in one game never overwrites
another game's quick save:

| Slot | Snapshot name for title `4D530002` |
| --- | --- |
| 1 | `xgrid-slot-4D530002-1` |
| 2 | `xgrid-slot-4D530002-2` |
| 3 | `xgrid-slot-4D530002-3` |
| 4 | `xgrid-slot-4D530002-4` |

The dashboard and a disc whose title id is not known yet use the legacy global
names `xgrid-slot-1` to `xgrid-slot-4`. Those names are still loadable and
deletable, so states written by an earlier XGrid remain usable. A per-title
load prefers the title's slot and falls back to the legacy global slot only
when the title's slot does not exist.

## Saving, loading and deleting

Use any of:

- **Emulation → Save State / Load State / Delete State**
- **F6** to save to the selected slot
- **F7** to load the selected slot
- The **Save** and **Load** buttons in the game view header and toolbar
- The **Save states** page in the sidebar for browsing and managing every
  title's states

A request is queued and executed on the core's main loop. The shell polls for
completion and shows a toast plus an Activity log line. Only one request runs at
a time; a second request is refused while the first is in flight, and queued
operations cannot be cancelled.

While an operation is pending, the status bar and **Save states** page show an
indeterminate progress bar with the operation and elapsed seconds, and the
manager's **Save** buttons are disabled until it finishes. A snapshot write
briefly stops the guest while the core serializes the VM state and flushes the
store. On a 64 MB guest with a local qcow2 HDD, steady slot and session writes
measured about 0.2-0.6 s (roughly 2.3 s for the first cold write) on the test
host. Saving stays synchronous on the core's main loop because a consistent
snapshot requires the stopped machine; a pending state is shown instead of an
asynchronous writer.

## Save-state manager

The **Save states** page groups snapshots by title. For each state it shows the
label, slot, title id, VM-state size, save time, core version, snapshot name and
a preview. The actions are:

- **Load** restores the state into the running title, or boots the title with
  it when no console is running.
- **Save here** overwrites an existing quick slot with the running machine.
- **Rename** changes only the XGrid label; the snapshot name and game image are
  not touched.
- **Delete** removes the snapshot from the core's store. This cannot be undone.
- **Open folder** shows the sidecar and preview folder.

The page also shows the **automatic session state** in its own read-only card.
It is separate from slots 1-4 and is owned by the automatic resume path.

## `xemu/xgrid-slots.json`

The shell writes a versioned sidecar beside the generated core configuration:

```text
<data>/xemu/xgrid-slots.json
```

Each entry records the snapshot name, title id, title, slot, user label, store
fingerprint and path, core version and build, disc and HDD paths, save time, the
VM-state size reported by the core, and the preview path. The store fingerprint
is a hash of the normalized snapshot-store path, so it identifies the HDD or
snapshot store without changing every time another snapshot is written.

A load checks the sidecar first. A title mismatch, a different snapshot store,
or a different core version or build is explained in the manager and in
Activity instead of silently loading. Snapshots written before the sidecar
existed have no metadata and remain loadable as legacy states.

A corrupt sidecar is copied to `xemu/xgrid-slots.corrupt.json`; the manager shows
an empty list and the next successful save writes a fresh sidecar. A partially
written `.tmp` file is ignored, so the previous sidecar stays authoritative.

## Previews

After a manual slot save completes, the shell asks the core for one screenshot
through the normal core capture path. The completed PNG is copied to:

```text
<data>/xemu/save-state-previews/
```

The temporary capture is then removed from the Screenshots folder, which stays
for player-requested F8 captures. The shell never decodes, filters or redraws a
live frame. Preview cleanup keeps at most 64 files and 64 MiB in that folder,
removes files no sidecar entry references, and removes the oldest previews
first. Deleting a state removes its preview. A preview is optional: the state
stays valid if the capture or copy fails.

## Boot with a save state

The library context menu offers:

- **Boot with last save state** — boots the title and restores its newest
  managed state.
- **Choose save state…** — opens the Save states page filtered to that title.

XGrid boots the title normally, waits for the guest's early boot (about 12
seconds), then validates the sidecar again against the running core's version,
build and snapshot store before loading. Loading during the first seconds of the
retail boot trips a DSP state assertion in the core.

## What is captured

A snapshot includes the VM state: CPU, RAM and devices. The preview is a
separate PNG captured through the core screenshot path; the snapshot itself no
longer embeds a thumbnail. The snapshot is stored inside the qcow2 HDD image, in
`xbox_snapshots.qcow2` when the Xbox HDD is raw or read-only, or in the Chihiro
qcow2, so it survives replacing the application folder.

State size depends on guest RAM and device state; compression shrinks the
stored footprint, especially on sparse RAM. The manager shows the stored
container size the core reports for each snapshot (the 64-byte header plus the
compressed payload on the primary core; the compressed `.hxs` file size on
Core2).

## Automatic session state

The session settings turn the automatic state into a resume-where-you-left-off
workflow:

- **Save state before power off** writes the automatic session snapshot when
  you power off, press Stop, or close the XGrid window.
- **Resume the saved session** restores that snapshot when Power On / Off
  starts the dashboard.
- **Autosave when paused** writes the same snapshot when the console pauses.
- **Autosave interval** writes it every 1 to 120 minutes while the console
  runs. **Off** disables the timer. Every accepted autosave restarts the
  interval, so a pause save is not followed by a second snapshot moments later.

The automatic snapshot is separate from slots 1-4. It uses two generations,
`xgrid-session` and `xgrid-session-backup`: each save writes the generation that
is not current and then updates `xemu/xgrid-session.json`, which records which
one is current. An interrupted save therefore never replaces the last good
session snapshot; the previous generation stays resumable and is overwritten on
the next save. A successful resume consumes both generations: the shell deletes
them and the sidecar, so the same old state is never restored twice.

The automatic snapshot needs the same requirements as a manual state:
save-state control over the control channel and a writable snapshot store.
Normally the sidecar is also the resume pointer. If it is missing, XGrid resumes
`xgrid-session` when present, or `xgrid-session-backup` when that is the only
generation left.

- The snapshot restores into a fresh machine. XGrid lets the console finish its
  early boot first, so the dashboard or game may appear for about 12 seconds
  before the saved state is restored.
- Launching a title from the Library starts it fresh unless you chose **Boot
  with last save state** or **Choose save state…**.
- If the snapshot is missing or cannot be read, the console continues booting
  normally and the Activity log records why.
- Autosaves run in the background and appear in Activity without a toast. If
  another save-state request is in flight, the trigger waits for the next tick;
  a stop waits for an in-flight automatic save before powering off.
- Use the same store (HDD image, `xbox_snapshots.qcow2` or the Chihiro qcow2)
  and core version that wrote the snapshot.
- The shell writes `xemu/xgrid-session.json` beside the snapshot with the core
  version and source commit, title id, title, disc and HDD paths, the current
  generation and the save time. If the sidecar says the snapshot came from
  another core build, title or hard-disk image, automatic resume is skipped with
  a readable Activity warning. The snapshot stays in the store for a later
  launch with a matching core build and title.

## Xbox snapshot store

A qcow2 HDD holds the snapshots itself. When the configured HDD is raw,
read-only or absent, the shell points `sys.files.snapshot_store_path` at
`xbox_snapshots.qcow2` in the XGrid data folder. The core creates that qcow2 on
the first boot and uses it for the slots and the session state. Keep the store
with the HDD image; a snapshot taken against one image does not belong to
another.

## Sega Chihiro

A Chihiro launch writes snapshots into `chihiro_snapshots.qcow2` in the launch's
data folder (the shell sets `snapshot_store_path`). The core creates the qcow2 on
the first boot. The DIMM's game data is stored as a delta against the netboot
image, so a slot is typically tens of megabytes.

Load a Chihiro slot with the same `.bin` image; the core rejects a snapshot
taken with a different game. Save states are refused while a cabinet link is
enabled.

## Core2 (xbased)

Core2 stores each state as `<data>/xemu/savestates/<snapshot-name>.hxs`. The
shell launches it with `--state-dir` pointing at that folder and records the
folder's fingerprint in `xemu/xgrid-slots.json`, so switching between the
primary core and Core2 shows the states as belonging to a different snapshot
store. The sidecar's core id check also refuses loading a primary-core state
with Core2 and vice versa.

Saving uses xbased's push-buffer savestate capture on a worker thread while the
`Console2` window keeps presenting; the request reports pending and then
completed or failed over the normal `SNAPSHOT` control commands. Loading checks
the state against the current disc and memory size, then restarts the Core2 run
from the state's XBE with the saved state loaded; the picture stays on screen
during the short restart and the current picture settings are kept. A state
for another game, another disc copy or another memory size is refused with the
reason shown in Activity and in the toast, leaving the running game alone. After
a live disc swap the current disc is the inserted one, so loading restarts the
run on that disc. Dashboard states reload with the dashboard's empty tray, or
with a disc inserted through live disc control; a core relaunch or return to
the dashboard (manifest feature `dashboard`, patch 0038) keeps the cache drives
and memory-card working folder across the next boot.

Core2 does not need the primary core's EEPROM/HDD firmware files for save
states; its own I/O data lives under `xemu/hdd/` and `xemu/mu/`. Because the
xbased state format differs from xemu/QEMU snapshots, do not expect a Core2
state to load in the primary core or to survive a change to a different
xbased Core2 build.

## Loading states in the running flow

For Core2, loading a slot queues the same one-at-a-time request as saving and
restarts the emulated run once the compatibility check passes. Loading while
paused starts the restored run paused, and repeated loads of the same state
produce the same paused state so TAS recordings bound to it match on replay.
The shell keeps the game window and session open, refreshes the title id and
statistics from the new run, and records the load in Activity. The automatic
session state uses the same Core2 store and restart path.

## Loading caveats

- Load into a machine that booted from the same store and disc configuration:
  the same HDD image and `xbox_snapshots.qcow2` on Xbox, or the same netboot
  `.bin` on Chihiro.
- The core restores the machine; the shell does not rewind its own library or
  settings.
- A failed load is reported in the Activity log. The core resumes the guest if
  the restore fails.
- Save states are not portable between different core versions or emulator
  implementations.
- **Delete State** removes the selected slot from the store. This cannot be
  undone.
- Active freeze toggles from the [Memory and cheats](memory-cheats.md)
  workbench stay enabled across a successful load: polling pauses while the
  save-state operation runs and then immediately re-writes the frozen values
  over the restored snapshot. A failed load resumes normal polling.

## If save states are disabled

Check **Activity** for the core control-channel error. The core needs a matching
build that opens the loopback channel; a blocked port or an older core makes the
menu report that save states are unavailable.

## Related pages

- [Playing games](playing-games.md) — pause, frame step and fast-forward.
- [Configuration](../reference/configuration.md) — data files and snapshot
  names.
- [Architecture](../reference/architecture.md) — the snapshot bridge.
