# Input

XGrid exposes up to four Xbox controllers. The keyboard always drives player 1;
a host controller can drive any player. The shell remaps and forwards all four
ports on Windows (XInput) and on Linux and macOS (SDL3), with the same player
assignment, dead zones and rumble on every host. Only a Chihiro launch leaves
the shell input sink empty; the cabinet reads its controls in the core.

## Default keyboard map

| Action | Keys |
| --- | --- |
| A / B / X / Y | `A` / `S` / `D` / `F` |
| D-pad | Arrow keys |
| Start / Back | `Enter` / `Backspace` |
| White / Black | `Q` / `E` |
| Left / right trigger | `Z` / `C` |

**Space** is reserved for the fast-forward 4× → 8× → normal cycle and is never
stored as a pad binding.

## Remapping

Open **Settings → Input**. Click a key button, press the new key, and press
**Esc** to cancel capture. A keyboard action can hold comma-separated keys.
**Reset input defaults** restores the shipped map.

## Controllers

- Windows loads `xinput1_4`, then `xinput1_3`, then `xinput9_1_0`; Linux and
  macOS load SDL3 from the system or from the packaged core directory.
- **Players** assigns one controller slot per Xbox port; **No gamepad** leaves a
  port empty. A Windows slot is an XInput user index; elsewhere it is SDL's
  connected-pad index.
- **Detected controllers** lists the backend names in slot order; **Refresh**
  re-enumerates after a pad is connected. Connecting or reconnecting a pad
  shows a **Gamepad connected** notification in the main window.
- A reader remembers the device GUID, so reconnecting the same pad keeps its
  player; a pad added during play fills its assigned slot.
- Player 1 merges keyboard and gamepad; players 2-4 use their gamepad only.
- The gamepad source per action applies to every player.
- A Chihiro launch reads cabinet controls through the core's own SDL path
  instead of the shell sink.
- Assigned gamepads keep publishing while the separate game window has focus;
  keyboard mappings and shell-only shortcuts need the shell window. The game
  window forwards F6, F7, F9, P and F10 and handles F8, F11, Space, Alt+Enter
  and Esc itself.

## Sticks and triggers

- Left/right radial dead zones.
- Trigger threshold.
- Invert left/right Y.
- Swap left and right sticks.

## Input test

**Settings → Input → Input test** shows buttons, stick axes, trigger travel,
rumble, backend and active slot for one player. Choose the player and use **Test
rumble** to pulse both motors. The panel works while idle and uses the same
readers as a running session. A Chihiro launch reads its cabinet controls in
the core, so the panel reports that the preview is unavailable.

## Per-title input profiles

A title can carry its own input profile from **Settings → Titles → gear → Input
profile**. It covers keyboard and gamepad bindings, player-to-port assignment,
stick dead zones, trigger threshold, Y inversion and stick swap. **Copy global
input** starts from the global map. The stored profile applies at launch on
every normal Xbox launch (Windows, Linux and macOS); the active mapping returns
to the global configuration when the console powers off. A Chihiro launch
reads its controls in the core.

## Rumble

The core returns XID actuator strengths to the shell, which applies them to the
assigned host pad on Windows, Linux and macOS. Vibration stops when the machine
is paused, a port is rebound or XGrid exits.

## Input recording and replay

The core can record the four-pad input stream and replay it over a save state.
Choose **Emulation > Record Input...** before playing and **Emulation > Replay
Input...** after loading the matching state. The replay follows the emulated
clock, so pause, frame step and fast-forward stay in sync. See
[Input recording and replay](Input-Recording).

## Application shortcuts

`F5` power, `P` pause, `F10` step, `F6`/`F7` save/load, `F8` screenshot, `F11`
fullscreen (the game window while running, the shell otherwise), `Space`
fast-forward, `Ctrl+O` open disc, `Ctrl+E` eject, `Ctrl+S` save settings.

See [Playing games](Playing-Games) and
[Keyboard shortcuts](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/shortcuts.md).

## Troubleshooting

- Controller missing: connect it and check the Activity log, Windows Game
  Controllers, or the host SDL3 device list.
- Wrong button: remap or reset defaults.
- Drift: raise the dead zone.
- No rumble: confirm the game sends an XID output report, the machine is
  running, and the host driver supports rumble for that pad.
- No input: check the Activity log. Assigned gamepads keep publishing while the
  session runs; keyboard mappings need the shell window focused. A backend
  error means the host SDL3/XInput runtime is unavailable.

Full guide: [Controllers and input](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/input.md).
