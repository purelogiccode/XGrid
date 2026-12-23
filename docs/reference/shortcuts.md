# Keyboard shortcuts

## Application

The nine shell actions below are configurable in **Settings → Shortcuts**:
click a row, press the new key (Esc cancels) and save. Conflicts are refused
with the owning action named, each row can be reset and **Reset all shortcuts**
restores these defaults. Menus show the configured gesture.

| Shortcut | Action |
| --- | --- |
| `F5` | Power on / off |
| `P` | Pause / resume the console |
| `F10` | Step one frame while paused |
| `F6` | Quick save to the selected slot |
| `F7` | Quick load from the selected slot |
| `F8` | Save a screenshot (core picture through the control channel; whole window only with no console) |
| `F9` | Start or stop a core-side MP4 video recording (MJPEG AVI without x264) |
| `F11` | Toggle fullscreen: the running game's own window, or the shell when no game is running |
| `Alt+Enter` | Toggle fullscreen on the core's game window |
| `Space` | Cycle fast-forward 4× → 8× → normal while a game is running |
| `Esc` | Leave the core window's fullscreen; in the shell, pause and leave fullscreen, stop the game and show the library, then close XGrid |
| `Ctrl+O` | Open a disc image (swaps the disc while running) |
| `Ctrl+E` | Eject the inserted disc |
| `Ctrl+S` | Save settings (Settings page only) |

The game window forwards `F6`, `F7`, `F9`, `P` and `F10` to the shell through a
core event, so quick save/load, recording, pause and frame step work while the
game window has focus. Remapping a shortcut changes the shell window and menu
gesture; those five default keys still work in the game window. `F8`, `F11`,
`Space`, `Alt+Enter` and `Esc` remain core-side keys in the game window.

`P`, `F10`, `F6`, `F7`, `Space`, fullscreen, live disc swap, recording, input
recording and guest memory work through the control channel. Screenshots are
written by the core from its own picture.
A shortcut is ignored while a text field has focus (except while a shortcut row
is capturing a new key), so typing still works.

The core's game window also handles `F11` and `Alt+Enter` itself when it has
focus. `Esc` in that window is forwarded to the shell, so the same sequence
(pause and leave fullscreen, stop and show the library, close XGrid) runs from
either window; the shell comes forward when the console stops. The shell stays
open behind the game window and the toolbar's **Fullscreen** button focuses the
game window after it changes the mode.

## Escape sequence

| Start | First `Esc` | Second `Esc` | Third `Esc` |
| --- | --- | --- | --- |
| Game running | Pause and leave fullscreen | Stop the game and show the library | Close XGrid |
| Game paused | Stop the game and show the library | Close XGrid | - |
| No game, library visible | Close XGrid | - | - |
| No game, other page | Leave fullscreen | - | - |
| Console cannot pause | Leave fullscreen | Stop the game and show the library | Close XGrid |

## Library

| Shortcut | Action |
| --- | --- |
| `Enter` | Launch or resume the selected game |
| Arrow keys | Move the selection through the grid or list |
| `Home` / `End` | Jump to the first or last visible game |
| `Shift+F10` or the Menu key | Open the selected game's context menu |
| `Ctrl`-click | Add or remove a game from the multi-selection |
| `Esc` | Close the context menu, dialog or panel |

The focused card keeps a visible accent ring. The context menu is the keyboard
path to covers, notes, collection membership, flags, save states, shader-cache
cleanup and shortcut creation; every entry also has a tooltip and an accessible
label.

## Controller navigation

A host controller assigned to player 1 can drive the shell without a keyboard or
mouse. The shell reads the mapped Xbox actions, so remapping a button in
**Settings › Input** remaps the shell shortcut too; the handheld preset restores
the standard map.

| Control | Shell action |
| --- | --- |
| D-pad or left stick | Move focus through Library cards, Settings controls and dialog buttons |
| A | Activate the focused control; on a Library card, launch or resume the game |
| B or Back | Back/cancel: close a dialog, leave Settings for the Library, or pause then stop a running game from the Library/Game page |
| Y | Open or focus the short action menu |
| LB / RB (Black / White by default) | Switch to the previous or next Settings tab; in the Library focus the cards or the action menu |
| Start | Pause or resume while the shell window has focus |
| Back + Start held together | Shell back action while the core game window has focus: first press pauses, next stops the game and brings the Library forward |

The focused control keeps a visible accent ring in the Library, Settings and
dialogs. On Settings controls, Left/Right adjusts a focused slider and cycles a
drop-down; A toggles a switch, cycles a drop-down or activates a button. B or
Back cancels the active dialog through its Cancel/Close button. Keyboard and
mouse behavior is unchanged: shell focus navigation consumes the mapped controls
only while the shell window has focus, and normal gameplay buttons pass through
while the core game window has focus except the Back+Start chord.

**View › Couch layout** (or **Settings › Appearance › Couch layout**) switches
the Library to large cover cards with a short action menu. **Settings ›
Appearance › Apply handheld preset** selects fullscreen game starts, the 2x
internal resolution scale, a 1280x800 startup window, the standard Xbox gamepad
map and the couch layout. See [Controllers and input](../guides/input.md).

## Default player-1 controls

| Xbox control | Keyboard |
| --- | --- |
| A | `A` |
| B | `S` |
| X | `D` |
| Y | `F` |
| D-pad | Arrow keys |
| Start | `Enter` |
| Back | `Backspace` |
| White | `Q` |
| Black | `E` |
| Left trigger | `Z` |
| Right trigger | `C` |

All bindings except **Space** are configurable in **Settings → Input**. See
[Controllers and input](../guides/input.md).

## Menus

| Menu | Entries |
| --- | --- |
| **File** | Open Disc…, Open Chihiro GD-ROM…, Choose Disc Image…, Eject Disc, Open Config Folder, Open Screenshots Folder, Open Recordings Folder, Exit |
| **Emulation** | Power On / Off, Stop, Pause / Resume, Step One Frame, Record Input / Stop Input Recording, Replay Input / Stop Input Replay, Save State (slot submenu), Load State, Delete State, Fullscreen |
| **View** | Library, Play history, Screenshots, Save states, Patches, Settings, Memory cards, Activity, Add library folder…, Rescan library, Open covers folder, Open screenshots folder, Save Screenshot, Record Video / Stop Recording, Show Log Dock, Couch layout, FPS Overlay, Diagnostics Overlay, Stats Overlay, Input Display Overlay, Fullscreen |
| **Help** | About XGrid |

`Ctrl+O`, `F8` and `F9` are also exposed in the File and View menus. Menu
gestures follow the shortcut map saved in **Settings → Shortcuts**.

## Sega Chihiro

The Chihiro cabinet has a separate keyboard, mouse and gamepad map. See
[Chihiro controls](../guides/chihiro-controls.md).
