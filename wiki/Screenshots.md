# Screenshots

XGrid writes PNG captures to `<data>/screenshots/`.

Open **View → Screenshots** to browse the gallery page. Click a picture to open
it, **Refresh** to re-read the folder, or **Open folder** to browse the PNGs.

## Capture

| Action | Shortcut | Menu |
| --- | --- | --- |
| Save a screenshot | `F8` | **View → Save Screenshot** |
| Open the folder | - | **View → Open Screenshots Folder** |

In fullscreen the toolbar is hidden, so the confirmation toast is not visible;
the file is still written to the screenshots folder.

The core captures its own picture in both hosting modes and writes
`xemu-YYYY-MM-DD-HH-MM-SS.png`. When no console is running, or if the core does
not answer the request, the shell captures its own window and writes
`screenshot-YYYYMMDD-HHMMSS.png`. Same-second captures get `-1`, `-2` and so on.

The capture includes the selected presentation filter, the colour and overscan
adjustments. The frame-rate and diagnostics overlays are presentation features,
so they are never written into a screenshot. The shell fallback includes the
whole window.

## Privacy

Screenshots stay local. XGrid does not upload, scan or attach them to
diagnostics. Game artwork may be copyrighted; share only what you have the right
to publish.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| `F8` does nothing | Close dialogs and try again. |
| The whole window is captured | The console is off or the core did not answer the screenshot request; this is the fallback. |
| The folder is empty | Check the data folder override (`--data-dir` or `XGRID_FRONTEND_DATA_DIR`). |
| The capture is black | Check the game view first. |

## More

- [Display and filters](Display-and-Filters)
- [Data folders](Data-Folders)
- [Screenshots guide](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/screenshots.md)
