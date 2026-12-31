# Playing games

This page covers the controls and session behavior around a running console.
Display tuning is in [Display and filters](display.md); controller mapping is in
[Controllers and input](input.md).

## The library and the game view

XGrid opens on the **game library**. Starting a title opens the core's separate
**Console** window above the frontend window and switches the shell to the
**game view**:

- the game-list button and the current title at the top;
- **Pause**, **Stop**, **Save**, **Load**, **Shot** and **Fullscreen** controls;
- the live console picture, drawn by the emulation core;
- status messages in the status bar and the activity log.

The **Console** window stays above the frontend while both are visible, so
clicking the shell does not cover the game.

When you stop the console, or the guest powers itself off, XGrid closes the game
view and returns to the library automatically. The library is the only
browsable page; there is no separate Console page to open.

Settings and Activity stay available while a game runs. Both have a **Return to
game** button, and saving the Settings page returns to the running picture
automatically. With no game running, saving returns to the Library. Choosing the
running title in the Library also returns to its picture.

## Power on and off

The Power control is in **Emulation → Power On / Off** (`F5`). It is no longer a
toolbar button:

- **Power On** boots the Xbox dashboard from the HDD image (for Core2, its
  `xemu/hdd/Partition2/xboxdash.xbe` when the manifest lists `dashboard`), or
  the selected disc if one is configured.
- **Power Off** shuts the guest down cleanly.
- **Stop** ends the session immediately and returns to the library.

By default XGrid stays open on the library after a normal power-off. Turn that
off under **Settings → System → Session → Keep XGrid open after power off** if
you want the window to close instead. A faulted core always stays open so the
error is visible.

## Starting a game

Launch from the Library, press `Ctrl+O` to open a disc, or use the toolbar's
**Open** button.

- If the console is stopped, XGrid starts it with the chosen disc and shows the
  game view.
- If the console is running and its core supports live disc control, XGrid
  inserts another disc into the running machine instead of rebooting. This is a
  tray cycle; the game notices a disc change. Both the primary core and Core2
  (whose manifest lists `disc-swap`) support live insertion and ejection.
- If the core manifest lacks live disc control, XGrid stops the core and
  restarts it with the chosen disc. A **Next disc** playlist change keeps the
  same play session and playlist position.
- Choosing the running title again returns to its picture instead of swapping
  the disc.

Live disc insertion goes through the control channel. If the channel is
unavailable, power off before changing the disc. A core without `disc-swap`
restores the restart-on-change fallback.

With Core2's `dashboard` manifest feature, a dashboard session stays in the
same Core2 process: insert a disc while the dashboard runs and launch it from
the guest dashboard, or let a title return to the dashboard or relaunch itself
(title updates and quick-reboot handoffs). Core2 keeps its window, cache drives
and memory-card working copies across that handoff. The shell follows the
reported title id: a title launched from the guest dashboard becomes the
session's game (with its play-history and play-time session), and a title
returning to the dashboard ends that session and restores the dashboard view
while the console stays powered on. The shell also applies the matching title's
live-tunable settings (input profile, presentation filter, frame-rate limit and
skip, colour, geometry, crop, anisotropy, FXAA, downsampling, shader
preset/parameters, aspect ratio, fit, exclusive fullscreen, presentation mode,
Vertical sync and HDR when the manifest lists those features) when the guest program changes, loads and
applies the matching title's per-title patch files once it is running, and
restores the global values on return to the dashboard. Launch-only settings such as renderer,
internal resolution, guest RAM, CPU clock, fullscreen/startup mode, console
video flags and audio still need a direct launch of the title.

## Play history

Every successful game launch starts a history session. It ends when the console
is stopped, the guest powers off or the core faults, and the **Play history**
page lists the title, local start and end time, duration and result. Open it
from **View > Play history** or the toolbar's **History** button.

The page keeps the newest 500 sessions in `<data>/play-history.json`. It is
separate from the Library's accumulated play time and **Recently played** list,
which stay in `settings.json`. Dashboard-only sessions and disc swaps do not add
rows. See [Play history](play-history.md).

## Network play

**Emulation > Network Play...**, or the toolbar's **Netplay** button, hosts or
joins a two- to four-console Xbox System Link room for the selected game. Every console
needs the same title and the Xbox dashboard network setting on **Automatic**.
While a network game runs, the game view header shows the room code and whether
the path is direct or relayed.

Stopping the game ends the room. See [Network play](network-play.md) for the
host/join flow, the DHCP bridge and troubleshooting.

For Xbox Live through the community Insignia service, select the **Xbox Live
(Insignia)** profile under **Settings → Network** and launch the title normally.
System Link and Insignia are mutually exclusive per launch; a Live-enabled title
shows a warning when launched through a System Link room. See
[Insignia mode](insignia.md).

## Pause and frame step

- **P** or **Emulation → Pause / Resume** pauses the machine on the next frame
  boundary. The last picture stays on screen with a **Paused** badge.
- **F10** or **Emulation → Step One Frame** advances exactly one frame while
  paused.
- Press **P** again to resume.

Pause and frame step go through the control channel.

With the shell window focused, a controller can press **Start** to pause or
resume, or **B** to pause and then stop and return to the Library. With the core
game window focused, hold **Back + Start** together to run the same back action:
the first press pauses, the next stops the game and brings the Library forward.
Normal gameplay buttons keep passing through; only the chord is consumed. See
[Controllers and input](input.md) for the complete controller shell map.

## Fast-forward

Press `Space` or use **Emulation → Fast-Forward** to cycle **4x → 8x →
normal (1x)**. The status bar shows **Running 4x** or **Running 8x** while
fast-forward is active.

The core scales the guest virtual clock, the APU frame pace and the vblank pace
together, so guest timers, the Xbox TSC and the picture all run faster. Host
audio is muted while fast-forward is active and resumes at normal speed when it
ends. The virtual clock stays continuous when returning to 1x, so timers and
audio resume at normal speed instead of waiting out the fast-forward offset. The
core draws a one-line speed badge over its own picture: **Fast-forward x4** or
**Fast-forward x8** while active, and **Normal speed (1x)** briefly when
returning to real time. The badge is not recorded or included in screenshots.

Fast-forward is bounded by host CPU throughput as well as rendering. A title
that already saturates single-core CPU emulation runs at its fastest achievable
rate rather than the full requested multiplier.

Fast-forward goes through the control channel, with the registered speed
message on the core window as a fallback. The game window handles `Space`
itself and mirrors the reported pace to the shell; the shell's **Emulation →
Fast-Forward** item and controller shortcut also work while its own window is
focused.

> `Space` is reserved for fast-forward. It is never stored as a pad binding.

## Changing discs

While the console runs:

- **File → Open Disc…** (`Ctrl+O`) chooses a new disc and inserts it or, on a
  core without live disc control, restarts the core with it.
- **File → Eject Disc** (`Ctrl+E`) opens the tray and leaves it empty when the
  core supports live disc control.
- Clicking another game in the Library swaps to that disc or restarts the core
  with it.
- A multi-disc playlist shows **Disc N of M** and a **Next disc** button; the
  same command is in the File menu. When the game asks for the next disc, a
  **Next disc** prompt names the next playlist image.

On a core with live disc control, the core changes the medium on its own loop,
so the guest sees a tray cycle rather than a reboot. Multi-disc games that ask
for the next disc accept the swap directly; Core2 performs the swap in place at
the guest CPU's pause point and advances the virtual tray change count. Choosing
another disc or **Next disc** on a core whose manifest lacks `disc-swap` stops
and restarts the core with the new image; a **Next disc** playlist restart keeps
the current playlist position and play session.

## Save states

XGrid exposes four snapshot slots and an optional automatic session snapshot.
Use `F6` / `F7`, the **Save** and **Load** buttons in the game view header or
the toolbar, or the **Emulation** menu. See [Save states](save-states.md).

## Screenshots

Press `F8`, use **Shot** in the main toolbar, or use
**View → Save Screenshot**. The core writes a PNG of the console picture to
`<data>/screenshots/` through the control channel. With no running console, or if the
core does not answer, the shell captures its own window instead.

`F8` works in the shell and in the core's own game window. A capture served by
the core is announced by the shell and appears in **Gallery** immediately.

Open the folder with **View → Open screenshots folder** or **File → Open
Screenshots Folder**.

## Video recording

Press `F9` or use **View → Record Video** to start a core-side MP4 video
recording (MJPEG AVI without x264); the same command stops it. Files go to
`<data>/recordings/`.

Recording works through the control channel because the core samples its own
picture; the shell never receives it. The recording includes the core's mixed
audio. See [Video recording](recording.md).

Use **Emulation > Record Input...** to capture the pad stream for replay over a
save state. See [Input recording and replay](input-recording.md).

## Fullscreen

- While a game runs in its own window, **F11**, the toolbar's **Fullscreen**
  button and **Emulation → Fullscreen** toggle that game window. The request
  goes to the core; the shell stays windowed.
- The game window also handles **F11** itself when it has focus.
- With no game running, **F11** toggles the shell instead: the shell chrome is
  hidden and the library fills the screen.
- In the fullscreen shell, **Esc** pauses a running game on the first press.
- Press **Esc** again to stop the game and return to the library.
- Press **Esc** once more to close XGrid from the library.

The shell fullscreen mode is separate from the core's **Start fullscreen** and
**Exclusive fullscreen** settings. Starting XGrid with `-f`, `-fullscreen` or
`--fullscreen` and a disc or `--autostart` starts the game window fullscreen and
leaves the shell windowed behind it; Core2 supports exclusive fullscreen when
its manifest lists `exclusive-fullscreen`, falling back to borderless fullscreen
when the display mode is unavailable.

## Session lifecycle

Settings under **Settings → System → Session** control the edges of a session:

| Setting | Behavior |
| --- | --- |
| **Power on when XGrid starts** | Boot the configured disc or dashboard when the window opens. A command-line autostart wins. |
| **Keep XGrid open after power off** | Stay on the library after a normal shutdown. |
| **Save state before power off** | Write the automatic session snapshot on Power off, Stop or window close. It rotates between two generations so an interrupted save keeps the previous state. |
| **Resume the saved session** | Restore the current session generation when Power On / Off starts the dashboard, then delete both generations. Launching a game from the Library starts it fresh. |
| **Autosave when paused** | Write the automatic snapshot when the console pauses. |
| **Autosave interval** | Write the automatic snapshot every 1 to 120 minutes while the console runs; Off disables the timer. |

The automatic snapshot needs save-state control over the control channel and a
writable HDD image.

## FPS, diagnostics and stats

The core draws the **Frame-rate overlay**, **Diagnostics Overlay** and **Stats
Overlay** over its own picture when **Settings → Graphics** or the **View** menu
enables them. All apply live and are never recorded or captured. **Stats
Overlay** is the 5DO-style panel at the top left with rolling p50/p95/p99/max
frame times, dropped frames, stage timing and a frame-time graph. Open
**Activity** for the same counters as text: present rate, average frame time,
guest flip rate, frame-time percentiles, draw calls, VRAM, renderer and audio
statistics.

## When something goes wrong

Open **Activity** first. It records the launch plan, renderer, RAM, disc, audio
backend and the first failure. See
[Troubleshooting](../reference/troubleshooting.md).
