# Screenshots

XGrid saves console screenshots as PNG files in the shell's data folder. The
capture path depends on who owns the picture:

- with the **in-process core**, the core captures its own frame and writes the
  PNG without the shell reading or copying pixels;
- on Windows with a **separate core process**, the shell captures the embedded
  core canvas directly, so the shell chrome is not included; on Linux the core
  owns its own window, so the shell falls back to the window capture;
- when no console is running, the shell captures the window instead.

Either way the file is a normal PNG that opens in any image viewer.

## Take a capture

| Action | Shortcut | Menu |
| --- | --- | --- |
| Save a screenshot | `F8` | **View → Save Screenshot** |
| Open the screenshots folder | - | **View → Open Screenshots Folder** |
| Open the folder from Settings | - | **Settings → System → Open** beside the data folder |

`F8` works while a game is running. With no console powered on, the shell
captures the window so the library, settings and Activity pages can be included
in a bug report. If the embedded canvas cannot be read, the shell falls back to
the window capture and records the saved path in Activity.

The confirmation toast is shown in the toolbar. In fullscreen the toolbar is
hidden, so the capture is still written and logged but no toast is visible.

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
| Shell canvas/window capture | `screenshot-YYYYMMDD-HHMMSS.png` |

Two shell captures taken in the same second get `-1`, `-2` and so on. The
patterns sort chronologically in a file browser.

## What is captured

- The core capture includes the emulated picture, the selected presentation
  filter, the colour and overscan adjustments and the core's FPS overlay if it
  is enabled.
- On Windows the shell capture includes the embedded core canvas only while a
  console is running. With no console, on Linux, or if the native canvas cannot
  be read, it includes the whole XGrid window.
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
| The file is the whole window | The console is off, or the embedded canvas could not be read; both use the window fallback. |
| The folder is empty | Check **View → Open Screenshots Folder**; the data folder may be overridden by `XGRID_FRONTEND_DATA_DIR` or `--data-dir`. |
| The capture is black | Check the core's renderer and the game view first. A black game view produces a black capture. |
| The folder is not writable | Fix permissions on the data folder and check the Activity log. |

## Related pages

- [Display and filters](display.md)
- [Video recording and instant replay](recording.md)
- [Data folders](../reference/data-folders.md)
- [Playing games](playing-games.md)
- [Logs and diagnostics](diagnostics.md)
