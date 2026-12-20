# Accessibility

XGrid is a desktop emulator, so accessibility mostly means **not hiding actions
behind a mouse** and **explaining what a control does before it is used**. The
shell follows the Fluent theme and keeps keyboard focus visible.

## Tooltips

Every interactive control in every window and page carries a tooltip: menus,
toolbar buttons, path boxes, file pickers, combo boxes, toggles, sliders, list
rows, tab headers, the first-run wizard and the update dialog. Tooltips are
written as short action descriptions, not as restatements of the label.

Hover over a control, or focus it and wait for the platform tooltip delay, to see
what it changes. Tooltips are also useful when a label is abbreviated, such as
**Config** for Settings or the icon-only toolbar buttons.

## Keyboard

The main window keeps a global key handler while a game is not typing. Shell
shortcuts are configurable in **Settings → Shortcuts** with capture, conflict
detection and per-row or full reset; menus show the saved gesture. The most
important defaults are:

| Key | Action |
| --- | --- |
| `F5` | Power on or off |
| `P` | Pause or resume |
| `F10` | Step one frame while paused |
| `F6` / `F7` | Quick save / quick load |
| `F8` | Save a screenshot |
| `F9` | Start or stop recording |
| `F11` | Toggle fullscreen on the running game's window, or the shell when idle |
| `Esc` | Pause and leave shell fullscreen; stop the game and show the library; close the shell |
| `Ctrl+O` / `Ctrl+E` | Open or swap a disc / eject |
| `Space` | Cycle fast-forward 4× → 8× → normal while running |

Text boxes and other typing targets keep their normal editing keys; shell
keyboard shortcuts are ignored while a text control has focus. The controller
focus ring can still move out of a text field with the D-pad or left stick.

## Focus and navigation

- `Tab` / `Shift+Tab` move through the current page in visual order.
- `Enter` activates the focused button; `Space` also activates it when a game is
  not running (while running, Space is fast-forward). `Esc` closes dialogs.
- In the Library, `Enter` launches the selected game, arrow keys move through
  the grid or list, `Home` / `End` jump to the first or last game, and
  `Shift+F10` or the Menu key opens the game context menu. The focused card has
  a visible accent ring.
- The Library supports multi-selection with `Ctrl`-click. The batch bar appears
  above the list and its buttons have text labels and tooltips.
- Every icon-only library control (favorite star, collection reorder arrows)
  carries an accessible name in addition to its tooltip.
- **Hover previews** is only a pointer aid: it shows a static render-test
  screenshot or imported custom cover, never live frames or video. The card
  tooltip, the game info panel and the context menu expose the same information
  from the keyboard. Turn the preview switch off under **Settings → Library** or
  in the library curation bar.
- Menus are reachable with `Alt` and the arrow keys.
- A player-1 controller can move the same focus ring in the Library, Settings
  and dialogs: D-pad/left stick moves, A accepts, B/Back cancels or returns to
  the Library, Y opens the short action menu and LB/RB switch Settings tabs.
  On Settings controls, Left/Right adjusts a slider or cycles a drop-down.
  `Start` pauses the console from the shell; `Back + Start` runs the back
  action while the core game window has focus. See
  [Keyboard shortcuts](../reference/shortcuts.md) for the complete map.
- **Settings → Appearance** also has **Couch layout** (large cover cards and the
  short action menu) and **Apply handheld preset** (fullscreen, 2x resolution,
  1280x800 window, standard gamepad map and couch layout). Keyboard and mouse
  behavior is unchanged; shell pad navigation only consumes its controls while
  the shell window has focus.
- The first-run wizard, donation dialog and update prompt are modal, so focus
  stays inside them until they are closed. Dialog Cancel/Close buttons also work
  with B/Back.
- Destructive actions (delete state, eject, stop) state their consequence before
  or after the action.

## Visual design

- **Settings → Appearance** offers **Dark**, **Light** and **System** themes, a
  **UI scale** from 75% to 150% for the main shell window, and six accent
  palettes (Blue, Emerald, Aqua, Violet, Amber, Crimson).
- Both palettes keep body, secondary and muted text at or above a 4.5:1
  contrast ratio against their background and surface colours; the accent is
  used for emphasis, not for long text.
- Keyboard and controller focus have a visible accent ring on buttons, lists,
  cover cards, check boxes, drop-downs, sliders, tabs and toggles.
- The log dock and Activity page use a monospace font so timestamps and levels
  line up. Both are selectable read-only text: select lines and press `Ctrl+C`,
  or use **Select all**, **Copy selected** and **Copy all** on the Activity page.
  Severity and category filters narrow the list without changing the log.
- The display can be scaled with the resolution-scale and window-size controls;
  the shell layout follows the desktop scale factor and the UI scale option.
- Shell fullscreen hides the shell chrome, not the console picture. The core
  draws only the overlays the user selected, so the picture is otherwise exactly
  what the console rendered and filtered.
- **Settings → Integrations** adds optional tray controls and opt-in Discord
  Rich Presence; the tray menu has labelled Show, Pause/Resume, Power off and
  Quit entries, and all shell shortcuts work without a mouse.

## Screen readers

Avalonia exposes control names and automation peers to the platform. Buttons
with text labels are announced by their label; icon-only toolbar buttons carry a
tooltip and an accessible name derived from the label text beside the icon. The
log list exposes each line as text.

If a control is announced without a useful name, report it with the window, the
control label and the platform screen reader. Accessibility reports use the same
diagnostics channel as other bugs; see
[Logs and diagnostics](diagnostics.md).

## Known limitations

- The emulator display is a separate top-level game window; a screen reader
  sees it as a single image, not as individual game elements. This is inherent
  to emulation.
- The frame presentation path is tuned for games and does not announce frames.
- The update and donation dialogs are intentionally small and centered; they do
  not resize with large text settings.
- High-contrast platform themes are not separately tested; the dark and light
  palettes and the system-theme switch are the supported baseline.
- The Chihiro gun games use the host cursor as an aiming device; keyboard-only
  aim is available for player 2, while player 1's gun is pointer-based.

## Reporting a problem

Include the window, the control, what you expected to hear or see, and the
platform (Windows/Linux/macOS), display scale and screen reader. The diagnostics
log and environment snapshot make the report actionable without a screen
recording.
