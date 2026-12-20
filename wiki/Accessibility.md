# Accessibility

XGrid aims to keep actions reachable from the keyboard and to explain controls
before they are used.

## Tooltips

Every interactive control has a tooltip: menus, toolbar buttons, path boxes, file
pickers, toggles, sliders, list rows, tab headers and dialogs. Hover or focus a
control to read what it does.

## Keyboard

Shell shortcuts are configurable in **Settings → Shortcuts** (capture, conflict
detection, reset); menus show the saved gesture. Defaults:

| Key | Action |
| --- | --- |
| `F5` | Power on/off |
| `P` | Pause/resume |
| `F10` | Step one frame while paused |
| `F6` / `F7` | Quick save / load |
| `F8` | Screenshot |
| `F9` | Start or stop recording |
| `F11` / `Alt+Enter` | Fullscreen on the game window, or the shell when idle |
| `Esc` | Leave the game window's fullscreen; pause and leave shell fullscreen; stop the game and show the library; close XGrid |
| `Ctrl+O` / `Ctrl+E` | Open/swap disc / eject |
| `Space` | Cycle fast-forward 4× → 8× → normal while running |

## Focus

- `Tab` / `Shift+Tab` move through the page.
- `Enter` activates; `Space` activates when a game is not running (while running
  it is fast-forward). `Esc` closes dialogs.
- In the Library, `Enter` launches the selected game, arrow keys move through the
  grid or list, `Home` / `End` jump to the ends, and `Shift+F10` or the Menu key
  opens the game menu. The focused card has an accent ring.
- The Library supports `Ctrl`-click multi-selection; the batch bar uses labelled
  buttons. Icon-only controls have accessible names.
- **Hover previews** is optional and pointer-only; it shows a static render-test
  screenshot or imported custom cover, never live frames or video. The same
  information is in the card tooltip, game info panel and context menu. Disable
  it in Settings or the library curation bar.
- A player-1 controller can move the same focus ring in the Library, Settings
  and dialogs: D-pad/left stick moves, A accepts, B/Back cancels or returns to
  the Library, Y opens the short action menu and LB/RB switch Settings tabs.
  In Settings, Left/Right adjusts a focused slider or cycles a drop-down.
  `Start` pauses from the shell; `Back + Start` runs the back action while the
  core game window has focus. See
  [Keyboard shortcuts](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/shortcuts.md).
- **Settings › Appearance** adds **Couch layout** (large cover cards and a short
  action menu) and **Apply handheld preset** (fullscreen, 2x resolution,
  1280x800 window, standard gamepad map and couch layout). Keyboard and mouse
  behavior is unchanged.
- Menus support `Alt` and the arrow keys.
- Modal dialogs keep focus until closed; Cancel/Close also works with B/Back.

## Visual

- **Settings → Appearance** offers Dark, Light and System themes, a 75%-150% UI
  scale for the main shell window and six accent palettes.
- Both palettes keep body, secondary and muted text at or above 4.5:1 contrast;
  focus rings use the active accent on buttons, lists, cover cards, check boxes,
  drop-downs, sliders, tabs and toggles for both keyboard and controller focus.
- **Settings → Integrations** adds optional tray controls and opt-in Discord
  Rich Presence; the tray menu is fully labelled for keyboard-free use.
- Monospace Activity/log lines; both are selectable and copyable.
- The display scale follows the desktop scale factor and the UI scale option.

## Screen readers

Avalonia exposes control names and automation peers. Text buttons are announced
by label; icon-only buttons have an accessible name and tooltip. The emulator
picture is a separate top-level game window, so screen readers announce the
shell controls rather than individual game elements.

## Known limits

- Game frames are not announced.
- Update/donation dialogs do not resize with large text settings.
- High-contrast themes are not separately tested; the dark, light and system
  themes are the supported baseline.
- Chihiro gun games use a pointer for player 1.

Report accessibility issues with the window, control, platform, display scale and
screen reader. See [Logging and diagnostics](Diagnostics).

Full page: [Accessibility](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/accessibility.md).
