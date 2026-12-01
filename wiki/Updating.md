# Updating XGrid

XGrid is portable. An update replaces the application folder, not your data,
firmware, HDD or games.

## Automatic check

After the window opens, XGrid asks GitHub for the latest release or tag. If a
newer version exists, a dialog offers **Download update**, **Open GitHub** or
**Later**. The download retrieves the package for this platform and verifies its
published SHA-256 before offering to open the installer or disk image. Nothing is
installed silently. The check is best-effort and never blocks startup.

Disable it with `XGRID_DISABLE_UPDATE_CHECK=1`. Set `XGRID_GITHUB_TOKEN` only to
raise the GitHub API rate limit.

## Download from the app

**Download update** stores the verified file under the platform local
application-data folder in `XGrid/updates/<version>/`. After verification the
dialog offers:

- **Run installer** on Windows (the installer only starts when you choose it);
- **Open disk image** on macOS;
- **Show download folder** when the release is an archive or AppImage.

A missing checksum entry, a size mismatch or a different hash stops the flow and
keeps nothing. You can delete the download folder at any time.

## Manual update

1. Download the archive for your platform from Releases.
2. Verify the SHA-256 checksum published beside it.
3. Close XGrid.
4. Replace the application folder.
5. Start XGrid.

Keep `<data>/settings.json`, covers, screenshots, recordings, the HDD image and
its snapshot store. Save states live in the HDD image or its snapshot store, not in the
application folder.

## What survives

| Item | Survives |
| --- | --- |
| `settings.json` | Yes |
| Local covers, screenshots and recordings | Yes |
| Online cover cache | Yes; safe to delete |
| Save states | Yes |
| BIOS, MCPX, EEPROM, HDD, games | Yes |
| Logs | Yes |

See [Data folders](Data-Folders) for the full map.

## Roll back

Keep the previous application folder until the new build has booted a title.
Restore it to roll back. Keep a copy of `settings.json` when testing a major
update; the loader repairs invalid values but cannot restore a removed field.

## More

- [Installation](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/installation.md)
- [Updating guide](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/updating.md)
- [Troubleshooting](Troubleshooting)
