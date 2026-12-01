# Updating XGrid

XGrid is portable: an update replaces the application folder, not your data,
firmware or game images. The shell checks for a newer GitHub release after the
main window opens.

## Automatic check

At launch, after the window is ready, XGrid asks GitHub for the latest release
or tag:

- **No update:** the check ends quietly and the log records the result.
- **Newer version:** a small dialog shows the running and available versions.
  Choose **Download update** to fetch the package for your platform, **Open
  GitHub** to browse the release yourself, or **Later** to keep using the
  current build.
- **No releases or no network:** the check is skipped. The application still
  starts.

## Download from the app

**Download update** retrieves the installer, AppImage or DMG that matches the
running platform:

1. XGrid downloads the file and the release's `SHA256SUMS` file.
2. It computes the file's SHA-256 and compares it with the published value. A
   missing entry, a size mismatch or a different hash stops the flow and keeps
   nothing.
3. Only a verified file is offered: **Run installer**, **Open disk image** or
   **Show download folder**.

XGrid never installs an update silently. The installer or disk image opens only
after you choose that action, and the download folder stays under
`%LOCALAPPDATA%\XGrid\updates\<version>\` (the platform local application-data
folder on Linux and macOS) so you can delete it or run the file later.

The check is best-effort. Set `XGRID_DISABLE_UPDATE_CHECK=1` to skip it, or set
`XGRID_GITHUB_TOKEN` to raise the GitHub API rate limit. The repository is
public, so a token is never required.

## Manual update

1. Download the archive for your platform from
   [Releases](https://github.com/purelogiccode/XGrid/releases).
2. Verify the SHA-256 checksum published beside the archive.
3. Close XGrid.
4. Replace the application folder with the new contents. Keep your data folder
   and your firmware, HDD and game images where they are.
5. Start XGrid. Settings, covers, screenshots and save states remain.

Do not copy the new application files over a running core or an open game. Let
the current session stop first.

## What survives an update

| Item | Location | Survives? |
| --- | --- | --- |
| Settings | `<data>/settings.json` | Yes |
| Local covers | `<data>/covers/` | Yes |
| Screenshots | `<data>/screenshots/` | Yes |
| Recordings, replays and input recordings | `<data>/recordings/` | Yes |
| Online cover cache | `<data>/covers-cache/` | Yes; safe to delete |
| Logs | platform local-app-data `XGrid/logs` | Yes |
| Save states | inside the HDD image, or its snapshot store | Yes |
| BIOS, MCPX, EEPROM, HDD, games | your own folders | Yes; XGrid never moves them |

See [Data folders](../reference/data-folders.md) for the full map.

## Roll back

Keep the previous application folder until the new build has booted a title.
To roll back, delete the new application folder and restore the previous one.
The data folder and save states are version-tolerant; a newer settings file is
repaired on load, so keep a copy of `settings.json` if you test a major update.

## Portable installs

Pass `--data-dir <path>` or set `XGRID_FRONTEND_DATA_DIR` to keep settings,
covers, screenshots and logs beside the application. The same folder can be
moved between machines with the same platform. Generated core files and caches
can be deleted and recreated.

## If the update does not start

1. Check the archive checksum.
2. Check the platform notes for SmartScreen, Gatekeeper or the Unix execute bit.
3. Read the first error in the Activity log or the rolling log.
4. Reinstall the previous build if the core cannot start.

See [Installation](installation.md) and
[Troubleshooting](../reference/troubleshooting.md).
