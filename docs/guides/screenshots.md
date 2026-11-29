# Screenshots

XGrid saves console screenshots as PNG files in the shell's data folder. The
capture path depends on who owns the picture:

- with the **in-process core**, the core captures its own frame and writes the
  PNG without the shell reading or copying pixels;
- with a **separate core process**, or when no console is running, the shell
  captures the window instead.

Either way the file is a normal PNG that opens in any image viewer.

## Take a capture

| Action | Shortcut | Menu |
| --- | --- | --- |
| Save a screenshot | `F8` | **View → Save Screenshot** |
| Open the screenshots folder | - | **View → Open Screenshots Folder** |
| Open the folder from Settings | - | **Settings → System → Open** beside the data folder |

`F8` works while a game is running. With no console powered on, the shell
captures the window so the library, settings and Activity pages can be included
in a bug report.

## Where the files go

Screenshots are written to:

```text
<data>/screenshots/
```

The data folder is documented in [Data folders](../reference/data-folders.md).
On Windows it is normally `%APPDATA%\XGrid\screenshots`; the rolling diagnostics
log is under `%LOCALAPPDATA%\XGrid\logs`.

### File names

| Capture path | Pattern |
| --- | --- |
| In-process core picture | `xemu-YYYY-MM-DD-HH-MM-SS.png` |
| Shell window fallback | `screenshot-YYYYMMDD-HHMMSS.png` |

Two shell captures taken in the same second get `-1`, `-2` and so on. The
patterns sort chronologically in a file browser.

## What is captured

- The core capture includes the emulated picture, the selected presentation
  filter and the core's FPS overlay if it is enabled.
- The shell capture includes the whole XGrid window: toolbar, game view, log
  dock and any visible overlays.
- The shell never invents a frame for the core capture. If the core cannot
  service a request, XGrid falls back to the window capture and records that in
  Activity.

## Sharing a capture

Screenshots can contain copyright-protected game artwork. Share only what you
have the right to publish. A screenshot is a local file; XGrid does not upload
it, scan it or include it in diagnostics.

For a bug report, attach the PNG or describe the frame. The automated report
never contains screenshots or game data.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| `F8` does nothing | A dialog may have focus. Close it and press `F8` again. |
| The file is the whole window | The console is off, or the core is running as a separate process. Both use the window fallback. |
| The folder is empty | Check **View → Open Screenshots Folder**; the data folder may be overridden by `XGRID_FRONTEND_DATA_DIR` or `--data-dir`. |
| The capture is black | Check the core's renderer and the game view first. A black game view produces a black capture. |
| The folder is not writable | Fix permissions on the data folder and check the Activity log. |

## Related pages

- [Display and filters](display.md)
- [Data folders](../reference/data-folders.md)
- [Playing games](playing-games.md)
- [Logs and diagnostics](diagnostics.md)
