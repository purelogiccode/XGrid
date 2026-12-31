# Playing games

## Library and game view

XGrid opens on the game library. The core opens its own game window titled
**Console** above the frontend window, so the shell keeps the library visible
while the game runs instead of switching to an empty picture page. Clicking the
shell does not cover the console. **Return to game** in the running banner, or
in Settings, brings the console window forward. Stopping the game, or a guest
power-off, leaves the library in place. There is no separate Console page.

Settings and Activity can be opened while a game runs. Both have a **Return to
game** button, and saving Settings returns to the running game automatically (or
to the Library when no game is running). Closing XGrid also closes the game
window.

## Play history

Each successful game launch starts a session. Stopping, powering off or a core
fault ends it, and [Play history](Play-History) lists the title, local start and
end time, duration and result. Open it from **View > Play history** or the
toolbar's **History** button. The newest 500 sessions live in
`<data>/play-history.json`, separate from the Library's play time and recent
list. Dashboard-only sessions and disc swaps, including a **Next disc**
restart on a core without live disc control, do not add rows.

## Network play

**Emulation > Network Play...**, or the toolbar's **Netplay** button, hosts or
joins a room for the selected game. An Xbox title uses a two- to four-console
System Link room and needs the dashboard network setting on **Automatic**. A Chihiro `.bin`
switches the dialog to **Chihiro Cabinet Link** and carries the two-cabinet link
through the lobby TCP relay. The game view header shows the room code and path.

Stopping the game ends the room. See [Network play](Network-Play).

## Power and sessions

- **Emulation → Power On / Off** (**F5**) powers the console on or off; there is
  no Power toolbar button.
- With no disc, XGrid boots the dashboard from the HDD image (for Core2, its
  `xemu/hdd/Partition2/xboxdash.xbe` when its manifest lists `dashboard`).
- By default the shell stays open on the library after shutdown.
- **Settings → System → Session** controls power-on at launch, stay-open,
  automatic session save and resume.

## Pause and step

- **P** pauses or resumes on the next frame boundary.
- **F10** advances one frame while paused.
- The last frame stays on screen with a **Paused** badge.

Both go through the core's local control channel.

With the shell window focused, a controller can press **Start** to pause or
resume, or **B** to pause and then stop and return to the Library. With the core
game window focused, hold **Back + Start** together to run the same back action:
the first press pauses, the next stops the game and brings the Library forward.
Normal gameplay buttons keep passing through; only the chord is consumed.

## Fast-forward

Press **Space** or **Emulation → Fast-Forward** to cycle **4× → 8× → 1×**.
The core scales the guest clock, APU frame pace and vblank together, and the
clock stays continuous on return so timers and audio resume at normal speed.
Host audio is muted while fast-forward is active. A core-drawn badge shows
**Fast-forward x4** or **x8** and briefly **Normal speed (1x)** when returning
to real time. Uses the control channel, with the core window's speed message as
a fallback. The game window handles Space and mirrors the reported pace to the
shell. Space is reserved for this shortcut. Fast-forward speed is also bounded
by host CPU throughput; CPU-bound titles may run slower than the requested
multiplier.

## Discs

- **Ctrl+O** or **File → Open Disc…** inserts a new disc, or restarts the core with it when its manifest lacks live disc control.
- **Ctrl+E** ejects and leaves the tray empty when the core supports live disc control.
- Clicking another Library game swaps to it (or restarts the core with it when
  its manifest lacks `disc-swap`).
- A multi-disc playlist shows **Disc N of M**; **Next disc** inserts the next
  disc from the playlist (live on the primary core and Core2), restarting the
  core only when its manifest lacks `disc-swap` while keeping the playlist
  position and play session. When the game asks for the next disc, a **Next
  disc** prompt names the next playlist image.
- Live swap goes through the core's local control channel. If the channel is
  unavailable, power off first. With Core2's `dashboard` feature, a disc
  inserted while the dashboard runs can be launched from the guest dashboard,
  and titles returning to the dashboard or relaunching themselves stay in the
  same Core2 process with cache drives and memory-card working copies kept.
  The shell follows the core's `TitleChanged`/`DashboardShown` events, switching
  the session to the matching library title or back to the dashboard without
  powering off. It also applies that title's live-tunable settings (input
  profile, filter, frame-rate limit/skip, colour, geometry, crop, anisotropy,
  FXAA, downsampling, shader preset/parameters, and aspect ratio, fit,
  exclusive fullscreen, presentation mode, Vertical sync and HDR when the
  manifest lists those features), loads the matching title's per-title patch files, and restores the global ones on
  dashboard return; launch-only settings still need a direct launch.

## Save states and screenshots

- **F6** / **F7** quick save / quick load the selected slot.
- **F8** saves a PNG. The core captures its own picture. `F8` works in the
  shell and in the core's own game window; use **Shot** in the main toolbar if
  the shell has focus.
- With no console running, or if the core does not answer, the shell captures
  its own window.
- Screenshots go to `<data>/screenshots/` and appear in **Gallery**.

## Video recording

- **F9** starts or stops a core-side MP4 video recording (MJPEG AVI without x264).
- Videos go to `<data>/recordings/` and include the core's mixed audio.
- The shell drives recording through the core's local control channel.
- **Emulation > Record Input...** captures the pad stream for replay over a save
  state.

See [Video recording](Recording) and
[Input recording and replay](Input-Recording).

## Fullscreen

**F11** toggles fullscreen on the core's game window while a game runs, and on
the shell when it does not. The game window also handles **F11** and
**Alt+Enter**, and forwards **Esc** to the shell so the same sequence runs from
either window. In the fullscreen shell, **Esc** pauses a running game and leaves
fullscreen; the next **Esc** stops the game and shows the library, and the next
closes XGrid. With no game running, **Esc** leaves fullscreen outside the
library and closes XGrid from the library.

Start XGrid with `-f`, `-fullscreen` or `--fullscreen` and a disc or
`--autostart` to open the game window fullscreen and keep the shell windowed
behind it. With no console autostart, the switch opens the shell fullscreen.
The core's **Start fullscreen** and **Exclusive fullscreen** settings control
its own game window; Core2 supports exclusive fullscreen when its manifest lists
`exclusive-fullscreen`, with a borderless fallback if the display mode is
unavailable.

## Overlay

**View → FPS Overlay** draws the core's present rate and average frame time over
the picture. **View → Diagnostics Overlay** adds presentation, limit, audio,
RAM, title and frame statistics in a core-drawn panel. **View → Stats Overlay**
draws the 5DO-style performance panel at the top left with rolling
p50/p95/p99/max frame times, dropped frames, cadence and a frame-time graph.
**View → Input Display Overlay** shows the four pads' buttons, sticks and
triggers. All toggles apply live, and none appears in screenshots or recordings.
Core2 draws the same four overlays and style controls when its manifest lists
`overlay-diagnostics`, `overlay-stats`, `overlay-input` and `overlay-style`.

Full guide: [Playing games](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/playing-games.md).
