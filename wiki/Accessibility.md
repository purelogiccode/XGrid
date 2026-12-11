# Accessibility

XGrid aims to keep actions reachable from the keyboard and to explain controls
before they are used.

## Tooltips

Every interactive control has a tooltip: menus, toolbar buttons, path boxes, file
pickers, toggles, sliders, list rows, tab headers and dialogs. Hover or focus a
control to read what it does.

## Keyboard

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
| `Space` | 4× fast-forward while running |

## Focus

- `Tab` / `Shift+Tab` move through the page.
- `Enter` activates; `Space` activates when a game is not running (while running
  it is fast-forward). `Esc` closes dialogs.
- In the Library, `Enter` launches the selected game, arrow keys move through the
  grid or list, `Home` / `End` jump to the ends, and `Shift+F10` or the Menu key
  opens the game menu. The focused card has an accent ring.
- The Library supports `Ctrl`-click multi-selection; the batch bar uses labelled
  buttons. Icon-only controls have accessible names.
- **Hover previews** is optional and pointer-only; the same information is in
  the card tooltip, game info panel and context menu. Disable it in Settings or
  the library curation bar.
- Menus support `Alt` and the arrow keys.
- Modal dialogs keep focus until closed.

## Visual

- Six accent palettes under **Settings → Appearance**.
- Dark theme with high-contrast body text.
- Monospace Activity/log lines; both are selectable and copyable.
- The display scale follows the desktop scale factor.

## Screen readers

Avalonia exposes control names and automation peers. Text buttons are announced
by label; icon-only buttons have an accessible name and tooltip. The emulator
picture is a separate top-level game window, so screen readers announce the
shell controls rather than individual game elements.

## Known limits

- Game frames are not announced.
- Update/donation dialogs do not resize with large text settings.
- High-contrast themes are not separately tested; the dark theme is the baseline.
- Chihiro gun games use a pointer for player 1.

Report accessibility issues with the window, control, platform, display scale and
screen reader. See [Logging and diagnostics](Diagnostics).

Full page: [Accessibility](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/accessibility.md).
