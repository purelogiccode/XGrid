# Controllers and input

XGrid exposes up to four Xbox controllers, one per port. The keyboard always
drives **player 1**; a host controller can drive any player. The shell remaps
and forwards pads on Windows (XInput) and on Linux and macOS (SDL3), so player
assignment, dead zones and rumble behave the same on every host. Only a Chihiro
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
the separate game window is active.

**Space** is reserved: press it to cycle fast-forward **4x → 8x → normal**
while a game runs. It is never stored as a pad binding, even if an older
settings file listed it.

## Remapping

Open **Settings → Input**.

1. Click the key button beside an action.
2. Press the new key.
3. Press **Esc** to cancel capture.

A keyboard action can hold several comma-separated keys. **Space** is owned by
the shell, so it is removed from captured and stored bindings. **Reset input
defaults** restores the shipped map; save the settings to apply it.

## Controllers

- Windows loads `xinput1_4`, then `xinput1_3`, then `xinput9_1_0`. Linux and
  macOS load SDL3 from the system or from the packaged core directory.
- If the host backend is unavailable, the keyboard still works and the Activity
  log reports why the pad backend did not load.
- **Settings → Input → Players** assigns one controller slot to each Xbox port.
  A Windows slot is an XInput user index; on Linux and macOS it is SDL's
  connected-pad index. The default maps slot 1 to player 1, slot 2 to player 2,
  and so on; choose **No gamepad** to leave a port empty.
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
  diagonals survive.

The shell owns host input whenever it publishes the four pad records. Assigned
gamepads keep publishing while the separate game window has focus; keyboard
input and shell-only shortcuts need the shell window, while the game window
forwards F6, F7, F9, P and F10 and handles F8, F11, Space, Alt+Enter and Esc
itself. A Chihiro launch bypasses the shell sink and reads its cabinet controls
through the core's own SDL path, so one physical pad is never fed to both
paths.

### Stick and trigger options

| Option | Meaning |
| --- | --- |
| **Left stick dead zone** | Radial percentage ignored around the left stick center. |
| **Right stick dead zone** | Same for the right stick. |
| **Trigger threshold** | Values below this report the trigger as released. |
| **Invert left stick Y** | Flips vertical motion on the left stick. |
| **Invert right stick Y** | Flips vertical motion on the right stick. |
| **Swap left and right sticks** | Exchanges the two stick reports. |

### Input test

**Settings → Input → Input test** shows the live state the shell publishes:
buttons, left and right stick axes, trigger travel, rumble strengths, the active
host slot and the backend. Choose **Player 1–4** to inspect another port, and
use **Test rumble** to pulse both motors on the selected pad.

The panel reads the same assigned readers the running session uses. It also
works while the console is idle, so a controller can be checked before a game
starts. A Chihiro launch reads its cabinet controls in the core, so the panel
reports that the preview is unavailable instead of opening a second copy of the
device.

### Per-title input profiles

A title can carry its own input profile without changing the global
configuration. Open **Settings → Titles**, choose the gear button beside the
override, and switch on **Input profile**. The profile covers the keyboard and
gamepad bindings, player-to-port assignment, both stick dead zones, trigger
threshold, Y inversion and stick swap. **Copy global input** starts from the
current global map; **Reset input defaults** starts from the shipped map.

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

## Sega Chihiro controls

The Chihiro cabinet has its own keyboard, mouse, gamepad and light-gun map,
including the Gundam cockpit and player 2 in gun games. See
[Chihiro controls](chihiro-controls.md).

## Troubleshooting

| Problem | Check |
| --- | --- |
| **Controller not detected** | Connect it and watch the Activity log; on Windows check Game Controllers, and on Linux/macOS check that SDL3 sees it. |
| **Wrong button** | Remap the action or reset defaults. |
| **Stick drifts** | Raise the dead zone. |
| **No input in game** | Confirm the console is running and check the Activity log for a pad backend error. Assigned gamepads keep publishing while the session runs; keyboard mappings need the shell window focused. |
| **Keyboard goes to the game field** | Click the console picture; the shell ignores pad input while a text control has focus. |
| **Player 2-4 does nothing** | Assign a controller slot to that port in **Settings → Input → Players** and confirm the controller is connected. |
| **No rumble** | The game must send an XID output report, the machine must be running, and the host driver must support rumble for that pad. |
