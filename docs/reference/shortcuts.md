# Keyboard shortcuts

## Application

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
| `Space` | Toggle 4× fast-forward while a game is running |
| `Esc` | Leave the core window's fullscreen; in the shell, pause and leave fullscreen, stop the game and show the library, then close XGrid |
| `Ctrl+O` | Open a disc image (swaps the disc while running) |
| `Ctrl+E` | Eject the inserted disc |
| `Ctrl+S` | Save settings (Settings page only) |

`P`, `F10`, `F6`, `F7`, `Space`, fullscreen, live disc swap, recording, input
recording and guest memory work through the control channel. Screenshots are
written by the core from its own picture.
`Space` is ignored while a text field has focus, so it can still type a space.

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
| **View** | Library, Screenshots, Settings, Activity, Add library folder…, Rescan library, Open covers folder, Open screenshots folder, Save Screenshot, Record Video / Stop Recording, Show Log Dock, FPS Overlay, Diagnostics Overlay, Fullscreen |
| **Help** | About XGrid |

`Ctrl+O`, `F8` and `F9` are also exposed in the File and View menus.

## Sega Chihiro

The Chihiro cabinet has a separate keyboard, mouse and gamepad map. See
[Chihiro controls](../guides/chihiro-controls.md).
