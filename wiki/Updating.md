# Updating XGrid

XGrid is portable. An update replaces the application folder, not your data,
firmware, HDD or games.

## Automatic check

After the window opens, XGrid asks GitHub for the latest release or tag. If a
newer version exists, a dialog offers to open the release page; choose **Later**
to continue. The check is best-effort and never blocks startup.

Disable it with `XGRID_DISABLE_UPDATE_CHECK=1`. Set `XGRID_GITHUB_TOKEN` only to
raise the GitHub API rate limit.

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
