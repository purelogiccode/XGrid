# Screenshots

XGrid saves console screenshots as PNG files in the shell's data folder. The
capture path depends on who owns the picture:

- the **core** captures its own frame and writes the PNG, requested through the
  control channel, without the shell reading or copying pixels;
- when no console is running, the shell captures the whole window instead.

Either way the file is a normal PNG that opens in any image viewer.

## Take a capture

| Action | Shortcut | Menu |
| --- | --- | --- |
| Save a screenshot | `F8` | **Shot** in the main toolbar, or **View → Save Screenshot** |
| Browse saved captures | - | **Gallery** in the main toolbar, or **View → Screenshots** |
| Open the screenshots folder | - | **View → Open Screenshots Folder** |
| Open the folder from Settings | - | **Settings → System → Open** beside the data folder |

`F8` works while a game is running, in either the shell window or the core's
own game window. With no console powered on, the shell captures the window so
the library, settings and Activity pages can be included in a bug report. If
the core does not answer the screenshot request, the shell falls back to the
window capture and records the saved path in Activity.

The **Shot** toolbar button is available without switching to the game page.
When the core's game window has focus, `F8` is handled by the core; the shell
announces the saved file, plays the shutter and refreshes **Gallery** if it is
open. If the shell is behind the game window, the notification is waiting on
the shell and the capture is already listed in **Gallery**.

Open **View → Screenshots** to browse captures in the dedicated gallery page.
Click a picture to open it, right-click for **Open folder**, **Open** and
**Delete**, use **Refresh** to re-read the folder, or **Open folder** to browse
the PNGs. The library page no longer shows the strip.

When a capture is confirmed, XGrid shows a camera notification in the
bottom-right of the main window and plays the shutter sound. This works in
fullscreen too; the capture is also written to Activity if audio is unavailable.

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
| Core picture (control channel) | `xemu-YYYY-MM-DD-HH-MM-SS.png` |
| Shell canvas/window capture | `screenshot-YYYYMMDD-HHMMSS.png` |

Both cores write the `xemu-` core-picture pattern; Core2 and the shell add
`-1`, `-2` and so on when a capture lands in the same second. The patterns sort
chronologically in a file browser.

## What is captured

- The core capture includes the emulated picture, the selected presentation
  filter, colour adjustments, FXAA/downsampling and the crop/overscan geometry.
  The presentation overlays (frame-rate, diagnostics, stats and input) are core
  presentation features and are not written into the capture. A Vulkan shader
  preset is presentation-only and does not replace the captured display image.
- The shell capture is used only when no console is running (or the core does
  not answer), and then includes the whole XGrid window.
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
| `F8` does nothing | A dialog may have focus. Close it and press `F8` again, or use **Shot** in the toolbar. |
| No notification while playing | The game window has focus, so the notification is drawn in the shell window; the shutter plays and the file is in **Gallery**. |
| The file is the whole window | The console is off, or the core did not answer the screenshot request; both use the window fallback. |
| The folder is empty | Check **View → Open Screenshots Folder**; the data folder may be overridden by `XGRID_FRONTEND_DATA_DIR` or `--data-dir`. |
| The capture is black | Check the core's renderer and the game view first. A black game view produces a black capture. |
| The folder is not writable | Fix permissions on the data folder and check the Activity log. |

## Related pages

- [Display and filters](display.md)
- [Video recording](recording.md)
- [Data folders](../reference/data-folders.md)
- [Playing games](playing-games.md)
- [Logs and diagnostics](diagnostics.md)
