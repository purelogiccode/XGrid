# Controllers and input

XGrid exposes up to four Xbox controllers, one per port. The keyboard always
drives **player 1**; a host controller can drive any player. A mouse can also
push player 1's left or right stick and drive bound pad actions. The shell
remaps and forwards pads through SDL3 on Windows, Linux and macOS, so player
assignment, dead zones and rumble behave the same on every host. SDL3 reads
Xbox/XInput controllers as well as DirectInput/HID PlayStation controllers such
as DualShock 4 and DualSense; if the bundled SDL3 runtime cannot be loaded on
Windows, the shell falls back to the native XInput reader. Only a Chihiro
launch leaves the shell input sink empty; the cabinet reads its controls in the
core.

## Default keyboard map

| Action | Key(s) |
| --- | --- |
| A | `A` |
| B | `S` |
| X | `D` |
| Y | `F` |
| D-pad up | `Up` |
| D-pad down | `Down` |
| D-pad left | `Left` |
| D-pad right | `Right` |
| Start | `Enter` |
| Back | `Backspace` |
| White | `Q` |
| Black | `E` |
| Left trigger | `Z` |
| Right trigger | `C` |

Keyboard presses are overlaid on the controller report; digital buttons combine.
The shell publishes pads for the whole running session. Keyboard input is
cleared when the shell loses focus, but assigned gamepads keep publishing while
the separate game window is active. Each published update carries a host
monotonic timestamp; the core reports the delay to its controller poll as the
Activity **Input** line and headless input-latency statistics.

**Space** is reserved: press it to cycle fast-forward **4x → 8x → normal**
while a game runs. It is never stored as a pad binding, even if an older
settings file listed it.

## Remapping

Open **Settings → Input**.

1. Click the key button beside an action.
2. Press the new key.
3. Press **Esc** to cancel capture.

A keyboard action can hold several comma-separated keys. **Space** is owned by
the shell, so it is removed from captured and stored bindings. Each action row
also chooses its gamepad source and an optional mouse button. **Reset input
defaults** restores the shipped map; save the settings to apply it.

## Controllers

- Windows prefers SDL3 beside the core, which covers Xbox/XInput pads and
  DirectInput/HID PlayStation controllers. If SDL3 cannot be loaded it falls
  back to `xinput1_4`, then `xinput1_3`, then `xinput9_1_0`. Linux and macOS
  load SDL3 from the system or from the packaged core directory.
- If the host backend is unavailable, the keyboard still works and the Activity
  log reports why the pad backend did not load.
- **Settings → Input → Players** assigns one controller slot to each Xbox port.
  An SDL slot is SDL's connected-pad index; a Windows slot on the XInput
  fallback is an XInput user index. The default maps slot 1 to player 1, slot 2
  to player 2, and so on; choose **No gamepad** to leave a port empty.
- **Detected controllers** lists the backend names the shell can see in slot
  order; **Refresh** re-enumerates after a controller is plugged in.
- Connecting or reconnecting a controller shows a **Gamepad connected**
  notification in the bottom-right of the main window and logs the device and
  player number.
- A reader remembers the device GUID when it first connects, so unplugging and
  reconnecting the same controller keeps its player. A controller added while a
  game runs fills its assigned slot.
- Player 1 merges the keyboard and its assigned gamepad; players 2-4 use their
  gamepad only.
- The physical source for each action is selected in **Settings → Input** and
  applies to every player.
- Triggers use a configurable threshold; sticks use radial dead zones so
  diagonals survive. Sticks can use a round or square gate, and face buttons
  can use the Xbox or Nintendo layout.
- Mouse input is captured by the core game window and mapped by the shell to
  player 1's stick and bound actions; see
  [Mouse stick and buttons](#mouse-stick-and-buttons).

The shell owns host input whenever it publishes the four pad records. Assigned
gamepads keep publishing while the separate game window has focus; keyboard
input and shell-only shortcuts need the shell window, while the game window
forwards F6, F7, F9, P and F10 and handles F8, F11, Space, Alt+Enter and Esc
itself. A Chihiro launch bypasses the shell sink and reads its cabinet controls
through the core's own SDL path, so one physical pad is never fed to both
paths.

### Controller types

Each player row in **Settings > Input > Players** has a controller slot and an
emulated controller type for that Xbox port. The type is saved in the global
input settings and in a title's input profile, and applies when the console
next starts.

| Controller | Emulated XID device | Behavior |
| --- | --- | --- |
| **Xbox Controller** | Microsoft `045e:0202`, gamepad | The default Duke gamepad. |
| **Xbox Controller S** | Microsoft `045e:0289`, gamepad S | Controller S identity for titles that request it. |
| **Steering wheel** | Microsoft gamepad id, wheel subtype `0x10` | The standard pad map drives it: the left stick steers, triggers are pedals, buttons and rumble work as mapped. |
| **Light gun** | Microsoft gamepad id, light-gun subtype `0x50` | Aims with the pointer over the core game window. Pointer left button fires and the right button reloads by reporting the gun off-screen briefly and firing. The assigned pad or keyboard also fires (A or right trigger) and reloads (left trigger); the right stick aims when the pointer is outside the picture. Calibration requests are accepted without an offset because the pointer aim is exact. |
| **Steel Battalion controller** | Capcom `0a7b:d000`, XID type `0x80` | A full 26-byte Steel Battalion report with the lights output accepted. The pointer over the picture aims after it moves, or the right stick aims while deflected; the fixed default keyboard and gamepad layout is below. |

A light gun or Steel Battalion controller reads the pointer over the core game
window, so keep the pointer inside the console picture to aim; outside the
picture the light gun reports off-screen. Keyboard controls need the shell
window focused; gamepads keep publishing while the core game window has focus.

Core2 (xbased) supports the same controller types and pointer behavior:
steering wheels use the standard report under the wheel subtype, light guns aim
and reload from the pointer, and Steel Battalion ports decode the full
seven-word state and accept pointer aim and the pointer buttons when the right
stick is centred. When Core2 is run directly without the shell input section,
xbased's default keyboard layout still drives player 1 and up to four SDL
gamepads hot-plug into the non-Steel-Battalion ports with rumble output; their
shoulder buttons act as White and Black.

#### Steel Battalion controller layout

The default layout is fixed; the keyboard rows below are read directly rather
than through the standard keyboard action map. Gamepad buttons and axes still
pass through the mapped host pad.

| Control | Gamepad | Keyboard |
| --- | --- | --- |
| Main weapon / sub weapon / lock-on | A / B / X | `J` / `K` / `L`, or pointer left / middle / right |
| Sight change | Y | `V` |
| Aiming lever | Right stick, or pointer over the picture | Pointer over the picture |
| Rotation lever | Left stick X | `A` / `D` |
| Sight-change stick | D-pad | Arrow keys |
| Left / middle / right pedal | Left-stick click / LT / RT | `Left Shift` / `S` / `W` |
| Gear up / down | RB / LB | `R` / `F` |
| Start | Start | `Enter` |
| Cockpit hatch / ignition | Back / Right-stick click | `H` / `I` |
| System switches (filter, oxygen, fuel, buffer, VT location) | — | `6`, `7`, `8`, `9`, `0` |
| Eject, open/close, map zoom, mode select, sub-monitor | — | `End`, `O`, `[`, `]`, `\` |
| Zoom in/out, FSS, manipulator, line colour | — | `Page Up`/`Page Down`, `B`, `M`, `,` |
| Washing, extinguisher, chaff, tank detach | — | `Z`, `X`, `C`, `Delete` |
| Override, night scope, F1/F2/F3 | — | `.`, `N`, `T`/`Y`/`U` |
| Weapon control main/sub/magazine | — | `Q` / `E` / `G` |
| Comm 1-5 | — | `1`-`5` |
| Tuner dial left/right | — | `Insert` / `Home` |

The cockpit hatch, ignition and the five system switches latch on each key or
button press. The gear starts in neutral and `R`/RB steps up (`N` to `1`-`5`);
`F`/LB steps down (`5` to `N` to `R`). The tuner wraps through 0-15 on each
`Insert`/`Home` press.

### Stick and trigger options

| Option | Meaning |
| --- | --- |
| **Left stick dead zone** | Radial percentage ignored around the left stick center. |
| **Right stick dead zone** | Same for the right stick. |
| **Trigger threshold** | Values below this report the trigger as released. |
| **Invert left stick Y** | Flips vertical motion on the left stick. |
| **Invert right stick Y** | Flips vertical motion on the right stick. |
| **Swap left and right sticks** | Exchanges the two stick reports. |
| **Nintendo face layout** | Swaps A/B and X/Y before the bindings so a Nintendo-layout controller's printed A and B, X and Y match the game prompts. |
| **Square left stick gate** | Stretches the left stick's circle onto a square: a full diagonal reports full on both axes, which some aiming games expect. |
| **Square right stick gate** | Same square gate for the right stick. |
| **Mouse stick** | Off, Left stick or Right stick: relative mouse motion pushes that stick for player 1. |
| **Mouse sensitivity** | 10 to 400%: 100% reaches full deflection at about 2000 pixels per second. |

### Mouse stick and buttons

The **Gamepad and mouse buttons** rows choose an optional mouse button for any
action: None, Left, Middle, Right, Back (X1) or Forward (X2). Mouse input drives
player 1 only, merges with the keyboard and gamepad report, and can combine
with them.

When **Mouse stick** is Left or Right, or any action has a mouse button bound,
click the core game window once to capture the mouse. The capture click itself
is not sent to the game. While captured, the pointer is held relative and
hidden, its motion pushes the chosen stick and its buttons drive the bound
actions. Press **Esc** or move focus away from the console window to release
it; the first Esc only releases the mouse, so the next Esc runs the usual pause
or stop sequence. The mouse stick uses the target stick's square-gate and
Y-inversion options, clamps at full deflection, and returns to the centre about
30 ms after the mouse stops. The sensitivity is saved with the global input
settings and any per-title input profile. A Chihiro launch keeps its own
cabinet mouse and pointer handling, and a Light gun or Steel Battalion port
keeps the pointer for aiming instead of capturing it for the mouse stick.

### Input test and calibration

**Settings → Input → Input test** shows the live state the shell publishes:
buttons, left and right stick positions, trigger travel, rumble strengths, the
active host slot and the backend. Choose **Player 1-4** to inspect another port,
and use **Test rumble** to pulse both motors on the selected pad.

The **Calibration** panel draws each stick against its current gate shape (round
or square) and dead-zone ring, with a live position dot and axis readout so a
controller's centre, travel and diagonals can be checked. Two trigger bars show
the reported travel with a yellow marker at the current release threshold; the
bar reports zero below the threshold and follows the trigger above it. When a
square gate is selected the outer gate outline switches from a circle to a
square, and changing the dead-zone or gate controls updates the drawing live.

The panel reads the same assigned readers the running session uses. It also
works while the console is idle, so a controller can be checked before a game
starts. A Chihiro launch reads its cabinet controls in the core, so the panel
reports that the preview is unavailable instead of opening a second copy of the
device.

### Per-title input profiles

A title can carry its own input profile without changing the global
configuration. Open **Settings → Titles**, choose the gear button beside the
override, and switch on **Input profile**. The profile covers the emulated
controller type per port, keyboard, gamepad and mouse button bindings,
player-to-port assignment, both stick dead zones and gate shapes, trigger
threshold, Y inversion, stick swap, Nintendo face layout and the mouse stick and
sensitivity. **Copy global input** starts from the current global map;
**Reset input defaults** starts from the shipped map.

The profile is stored on the title override and applies when that title starts.
The active mapping returns to the global configuration when the console powers
off. Switching discs in a running session does not change the active input
profile. Turning the switch off inherits the global configuration again. The
shell applies the profile on every normal Xbox launch (Windows, Linux and
macOS); a Chihiro launch reads its controls in the core.

### Rumble

The core sends the game's XID actuator strengths back to the shell, and the
shell applies them to the assigned host pad on Windows, Linux and macOS.
Rumble stops when the machine is paused, a port is rebound or XGrid exits. SDL
rumble is re-issued while it runs, so a game that holds a long vibration does
not lose it between updates.

## Application shortcuts

These are shell shortcuts, not gamepad bindings:

| Key | Action |
| --- | --- |
| `F5` | Power on / off |
| `P` | Pause / resume |
| `F10` | Step one frame while paused |
| `F6` / `F7` | Quick save / quick load |
| `F8` | Save a screenshot |
| `F9` | Start or stop recording |
| `F11` | Toggle fullscreen on the running game's window, or the shell when idle |
| `Space` | Cycle fast-forward 4× → 8× → normal |
| `Esc` | Pause and leave shell fullscreen; stop the game and show the library; close XGrid |
| `Ctrl+O` | Open a disc image (swaps the disc while running) |
| `Ctrl+E` | Eject the inserted disc |
| `Ctrl+S` | Save settings (Settings page) |

Pause and frame step work through the core control channel. Fast-forward works
through the control channel; when the core's own window has focus, it also
handles Space itself.

See [Keyboard shortcuts](../reference/shortcuts.md) for the full list.

## Couch and controller navigation

The shell maps player 1's host pad to focus navigation, activation, the back
action and the short action menu. The shell reads the processed Xbox actions,
so remapping a face button, shoulder, D-pad or stick in **Settings › Input**
also moves the shell shortcut; the default map is shown below.

| Control (default) | Shell action |
| --- | --- |
| D-pad / left stick | Move focus in the Library, Settings and dialogs; held directions repeat |
| A | Accept or activate the focused control; on a Library card, launch the selected game |
| B / Back | Back or cancel: close a dialog, return from Settings to the Library, or pause and then stop a running game |
| Y | Open or focus the short action menu |
| LB / RB (Black / White) | Previous/next Settings tab; in the Library focus the cards or the action menu |
| Start | Pause/resume while the shell window has focus |
| Back + Start | While the core game window has focus, run the shell back action: pause first, then stop and show the Library |

The focused control has a visible accent ring everywhere pad navigation works.
In Settings, Left/Right changes a focused slider or drop-down, A toggles a
switch, cycles a drop-down or activates a button, and B/Back activates the
dialog's Cancel/Close button. The Library keeps its keyboard arrow/Enter
behavior and mouse clicks; pad navigation adds a second focus path without
changing the first. While the shell window has focus and a game is running, the
shell consumes the mapped navigation controls so they do not leak into the
game; while the core game window has focus, gameplay buttons pass through except
the Back+Start chord.

### Couch layout and short action menu

Turn on **View › Couch layout** or **Settings › Appearance › Couch layout** to
switch the Library to the big-picture layout:

- large cover-art cards replace the dense filter and curation bars;
- a short **Actions** menu shows the selected game title with **Launch /
  Resume**, **Pause**/**Resume**, **Stop game**, **Return to game**, **Game
  info**, **Settings** and **Standard layout** entries;
- **Y** opens or focuses the action menu in the standard layout as well, and
  **B**/Back closes the temporary menu;
- the focused card and every focused button keep the accent focus ring, and the
  cover art is still decoded from local/online cover files only — the shell
  never receives core frames.

The choice is stored as `CouchLayout` in `settings.json` and is restored on the
next launch.

### Handheld preset and Steam Deck

**Settings › Appearance › Apply handheld preset** fills the settings draft with
a Steam Deck-style configuration:

- **Start fullscreen** for the core's own game window (exclusive fullscreen
  stays off);
- internal resolution scale **2x** and a **1280x800** startup window;
- the standard Xbox controller mapping and default stick/trigger options for
  players 1-4, without touching keyboard bindings;
- **Couch layout** for the Library and its short action menu.

The button only edits the draft; choose **Save settings** to persist it. The
preset keeps unrelated firmware, audio, network and library settings.
On a Steam Deck or similar handheld, run the Linux AppImage inside `gamescope`
with the preset saved and use the shell shortcuts above for Library browsing,
launch, pause, stop and returning to the Library. Suspend/resume, audio-device
changes and reconnecting a controller are handled by the host backend; use the
following checklist when validating a handheld build:

1. Launch the AppImage under `gamescope`/fullscreen, apply and save the preset,
   and launch a title with A from the couch Library.
2. Pause with Start or Back+Start, resume, stop and confirm the Library is in
   front with the focused card visible.
3. Suspend and resume the device while a game is paused and while it is running.
4. Switch the audio output device in Settings and confirm the running session
   keeps audio or reports the next-launch message cleanly.
5. Disconnect and reconnect the controller and confirm it returns to player 1
   and pad focus navigation still works.

## Input recording and replay

The core can record the four-pad input stream and replay it over a save state.
Choose **Emulation > Record Input...** before playing and **Emulation > Replay
Input...** after loading the matching state. The replay follows the emulated
clock, so pause, frame step and fast-forward stay in sync. See
[Input recording and replay](input-recording.md).

## Memory units

Each controller has two expansion slots for Xbox memory units. Open the
**Memory cards** page to attach or create an 8 MB FATX card, then browse and
export its saves. See [Memory cards and save data](memory-cards.md).

The same expansion slots accept an Xbox Live Communicator headset through
**Settings > Audio**. A slot holds either a memory card or the headset; see
[Audio](audio.md#xbox-live-communicator-headset).

## Sega Chihiro controls

The Chihiro cabinet has its own keyboard, mouse, gamepad and light-gun map,
including the Gundam cockpit and player 2 in gun games. See
[Chihiro controls](chihiro-controls.md).

## Troubleshooting

| Problem | Check |
| --- | --- |
| **Controller not detected** | Connect it and watch the Activity log; on Windows check Game Controllers for Xbox pads and Game Controllers or DirectInput/HID device properties for PlayStation pads, and on Linux/macOS check that SDL3 sees it. |
| **Wrong button** | Remap the action or reset defaults. |
| **Stick drifts** | Raise the dead zone and check the calibration panel. |
| **Mouse stick or mouse buttons do nothing** | Set **Mouse stick** or bind a mouse button, then click the console window to capture the mouse. The first Esc releases it. |
| **Mouse stick keeps moving after the mouse stops** | Wait about 30 ms for the smoothed speed to decay, or press Esc to release the mouse. |
| **Nintendo A/B or X/Y are swapped** | Turn **Nintendo face layout** on for a Nintendo-layout controller and off for an Xbox-layout controller. |
| **Diagonal stick pushes feel too fast or too weak** | Switch the stick's **Square gate** or round gate; round reports about 0.7 on each axis at full diagonal, square reports full on both. |
| **No input in game** | Confirm the console is running and check the Activity log for a pad backend error. Assigned gamepads keep publishing while the session runs; keyboard mappings need the shell window focused. |
| **Light gun does not aim** | Move the pointer over the console picture in the core game window; outside the picture the gun reports off-screen. |
| **Steel Battalion controller has no input** | Check the port's controller type is **Steel Battalion controller**; the keyboard layout needs the shell window focused and uses the keys in the layout table. |
| **Keyboard goes to the game field** | Click the console picture or shell window; shell keyboard shortcuts are ignored while a text control has focus. |
| **Player 2-4 does nothing** | Assign a controller slot to that port in **Settings → Input → Players** and confirm the controller is connected. |
| **No rumble** | The game must send an XID output report, the machine must be running, and the host driver must support rumble for that pad. |
