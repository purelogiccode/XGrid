# Input

XGrid exposes up to four Xbox controllers. The keyboard always drives player 1;
a host controller can drive any player, and the mouse can push player 1's left or
right stick and drive bound actions. The shell remaps and forwards all four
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

Each published pad update carries a host monotonic timestamp. The core reports
the delay from publishing an update to its controller poll as the Activity
**Input** line and in headless `inputLatency*` summary fields.

## Remapping

Open **Settings → Input**. Click a key button, press the new key, and press
**Esc** to cancel capture. A keyboard action can hold comma-separated keys. Each
action row also picks its gamepad source and an optional mouse button.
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
  and Esc itself. The secondary xbased core's `Console2` window provides the
  same shortcuts and reports focus/minimize changes for auto-pause.
- Mouse stick and mouse buttons drive player 1. Click the core game window to
  capture the mouse when the mouse stick or a mouse button binding is active;
  Esc or leaving the window releases it. The core forwards relative motion and
  five buttons through the shared input section and the shell maps them.

## Controller types

Each player row in **Settings > Input > Players** also chooses the emulated
controller for that Xbox port: **Xbox Controller**, **Xbox Controller S**,
**Steering wheel**, **Light gun** or **Steel Battalion controller**. The
choice is part of the global input settings and a title's input profile.

- **Steering wheel** uses the standard pad map with the wheel XID subtype.
- **Light gun** aims with the pointer over the core game window: left click
  fires and right click reloads off-screen. The assigned pad can fire with A or
  right trigger and reload with left trigger; the right stick aims when the
  pointer is outside the picture.
- **Steel Battalion controller** emits the full 26-byte report. The pointer over
  the picture aims after it moves, or the right stick aims while deflected. The
  fixed keyboard layout uses `J`/`K`/`L` for main/sub/lock-on, `V` for sight
  change, `A`/`D` rotation, arrows sight, `Left Shift`/`S`/`W` pedals, `R`/`F`
  gear, `Enter` start, `H`/`I` hatch and ignition, `6`-`0` system switches,
  `Q`/`E`/`G` weapon control, `1`-`5` comms and `Insert`/`Home` tuner. The
  gamepad maps A/B/X/Y to main/sub/lock-on/sight change, sticks to aim and
  rotation, triggers to pedals, shoulders to gears, Start to Start, Back to
  hatch and right-stick click to ignition. Hatch, ignition and the five system
  switches latch on a press.

Core2 (xbased) supports the same controller types: steering wheels use the
standard report under the wheel subtype, light guns aim and reload from the
pointer, and Steel Battalion ports decode the full seven-word state and accept
pointer aim and pointer buttons when the right stick is centred. Run directly
without the shell input section, Core2 keeps xbased's default keyboard layout
for player 1 and hot-plugs up to four SDL gamepads into the non-Steel-Battalion
ports with rumble output; their shoulder buttons act as White and Black.

Keyboard controls need the shell window focused; gamepads keep publishing while
the core game window has focus. See
[Controllers and input](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/input.md#controller-types)
for the complete layout table and the light-gun reload behavior.

## Sticks, triggers and mouse

- Left/right radial dead zones.
- Trigger threshold.
- Invert left/right Y.
- Swap left and right sticks.
- Nintendo face layout (swap A/B and X/Y).
- Square left and right stick gates: a full diagonal reports full on both axes.
- Mouse stick (Off, Left stick or Right stick) and sensitivity (10-400%);
  100% reaches full deflection at about 2000 pixels per second.
- Bindable mouse buttons: each action can choose None, Left, Middle, Right,
  Back (X1) or Forward (X2).

Click the console picture to capture the mouse when the mouse stick or a mouse
button binding is active. The capturing click is not sent to the game; while
captured, relative motion pushes the chosen stick (using its gate and Y
inversion options) and buttons drive the bound actions for player 1. The first
Esc releases the mouse; focus loss also releases it. The mouse stick returns to
centre about 30 ms after motion stops. A Chihiro launch keeps its own cabinet
mouse handling, and a Light gun or Steel Battalion port keeps the pointer for
aiming.

## Input test and calibration

**Settings → Input → Input test** shows buttons, stick positions, trigger
travel, rumble, backend and active slot for one player. The **Calibration**
panel draws each stick's round or square gate, dead-zone ring and live position
dot, and draws both trigger bars with a yellow marker at the current release
threshold. Choose the player and use **Test rumble** to pulse both motors. The
panel works while idle and uses the same readers as a running session. A Chihiro
launch reads its cabinet controls in the core, so the panel reports that the
preview is unavailable.

## Per-title input profiles

A title can carry its own input profile from **Settings → Titles → gear → Input
profile**. It covers the emulated controller type per port, keyboard, gamepad
and mouse button bindings, player-to-port assignment, stick dead zones and gate
shapes, trigger threshold, Y inversion, stick swap, Nintendo face layout and the
mouse stick and sensitivity. **Copy global input** starts from the global map. The stored profile applies at launch on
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
- Drift: raise the dead zone and check the calibration panel.
- Mouse stick or buttons do nothing: set Mouse stick or bind a mouse button,
  then click the console window to capture the mouse; the first Esc releases it.
- Wrong Nintendo A/B or X/Y: toggle Nintendo face layout.
- No rumble: confirm the game sends an XID output report, the machine is
  running, and the host driver supports rumble for that pad.
- No input: check the Activity log. Assigned gamepads keep publishing while the
  session runs; keyboard mappings need the shell window focused. A backend
  error means the host SDL3/XInput runtime is unavailable.

Full guide: [Controllers and input](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/input.md).
