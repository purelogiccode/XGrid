# Input

XGrid exposes up to four Xbox controllers. The keyboard always drives player 1;
a host controller can drive any player. The shell remaps and forwards all four
ports through SDL3 on Windows, Linux and macOS, which reads Xbox/XInput pads as
well as DirectInput/HID PlayStation controllers such as DualShock 4 and
DualSense; on Windows it falls back to native XInput if SDL3 cannot be loaded.
Player assignment, dead zones and rumble behave the same on every host. Only a
Chihiro launch leaves the shell input sink empty; the cabinet reads its
controls in the core.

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

- Windows prefers SDL3 beside the core (covering Xbox/XInput and
  DirectInput/HID PlayStation pads) and falls back to `xinput1_4`, then
  `xinput1_3`, then `xinput9_1_0`; Linux and macOS load SDL3 from the system or
  from the packaged core directory.
- **Players** assigns one controller slot per Xbox port; **No gamepad** leaves a
  port empty. A slot is SDL's connected-pad index, or an XInput user index when
  Windows falls back to XInput.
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

## Controller navigation

A host controller assigned to player 1 can drive the shell without a keyboard
or mouse. The shell follows the mapped Xbox actions, so remapping in
**Settings › Input** moves the shell shortcut too.

| Control (default) | Shell action |
| --- | --- |
| D-pad / left stick | Move focus through Library cards, Settings controls and dialogs |
| A | Accept/activate; on a Library card, launch or resume the game |
| B / Back | Back/cancel: close a dialog, return from Settings to the Library, or pause then stop a running game from the Library/Game page |
| Y | Open or focus the short action menu |
| LB / RB (Black / White) | Previous/next Settings tab; in the Library focus the cards or the action menu |
| Start | Pause/resume while the shell window has focus |
| Back + Start | While the core game window has focus, run the shell back action: pause first, then stop and show the Library |

The focused control keeps a visible accent ring in the Library, Settings and
dialogs. In Settings, Left/Right adjusts a focused slider or cycles a drop-down,
and A toggles switches, cycles drop-downs or activates buttons. B/Back cancels
the active dialog. Keyboard and mouse behavior is unchanged; while the shell
window has focus the shell consumes its navigation controls, while normal
gameplay buttons pass through when the core game window has focus except the
Back+Start chord.

### Couch layout and handheld preset

Turn on **View › Couch layout** or **Settings › Appearance › Couch layout** for
the big-picture Library: large cover cards replace the dense filter/curation
bars and a short **Actions** menu offers Launch/Resume, Pause/Resume, Stop game,
Return to game, Game info, Settings and Standard layout. **Y** opens or focuses
the menu in the standard layout too, and B/Back closes the temporary menu.

**Settings › Appearance › Apply handheld preset** fills the draft with fullscreen
game starts (exclusive fullscreen off), the 2x internal resolution scale, a
1280x800 core window, the standard Xbox gamepad map and stick defaults for
players 1-4, and the couch layout. Save the Settings page to keep it. Keyboard
bindings and unrelated firmware, audio, network and library settings stay as
they are. The Linux AppImage on a Steam Deck should be run under `gamescope`
with the preset saved; see the checklist in
[Controllers and input](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/input.md#handheld-preset-and-steam-deck).

## Memory units and headset

Each controller has two expansion slots for Xbox memory units and the Xbox Live
Communicator headset. Memory cards are managed on the **Memory cards** page; the
headset is configured in **Settings > Audio**. A slot holds either a card or the
headset. See [Memory cards](Memory-Cards) and [Audio](Audio).

## Troubleshooting

- Controller missing: connect it and check the Activity log, Windows Game
  Controllers (Xbox pads) or DirectInput/HID game controller properties
  (PlayStation pads), or the host SDL3 device list.
- Wrong button: remap or reset defaults.
- Drift: raise the dead zone.
- No rumble: confirm the game sends an XID output report, the machine is
  running, and the host driver supports rumble for that pad.
- No input: check the Activity log. Assigned gamepads keep publishing while the
  session runs; keyboard mappings need the shell window focused. A backend
  error means the host SDL3/XInput runtime is unavailable.

Full guide: [Controllers and input](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/input.md).
