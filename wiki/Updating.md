# Updating XGrid

XGrid is portable. An update replaces the application folder, not your data,
firmware, HDD or games.

## Automatic check

After the main window opens, XGrid checks a signed release manifest at most once
per day. The manifest lists the version, channel and one package per platform,
and every package row carries its signed size and SHA-256. If a newer version
exists, the dialog offers **Download update**, **Open GitHub**, **Skip this
version** or **Later**.

The check is best-effort and never blocks startup. Offline and metered
connections skip the automatic check. Disable it with
`XGRID_DISABLE_UPDATE_CHECK=1`, or use **Settings → Updates** to change the
channel (`stable` or `beta`), run **Check now**, or turn the startup check off.

No signed manifest is published for older releases, so XGrid falls back to the
read-only GitHub release check. Set `XGRID_GITHUB_TOKEN` only to raise the
GitHub API rate limit.

## Download from the app

**Download update** fetches the package named by the manifest and writes it to
the platform local application-data folder in `XGrid/updates/<version>/`.
XGrid checks the exact signed size and SHA-256, retries a failed download a
bounded number of times and deletes every failed partial file. After
verification the dialog offers:

- **Run installer** on Windows (the installer only starts when you choose it);
- **Open disk image** on macOS;
- **Show download folder** when the release is an archive or AppImage.

The update state (`update-state.json`), last check and skipped version live
beside the verified downloads and are shared with `XGrid.Cli`. Nothing is
installed silently.

## Skip a version

Choose **Skip this version** in the prompt, or run
`XGrid.Cli update skip <version>`. XGrid hides that version until a newer
release is published.

## Command line

```text
XGrid.Cli update check [--channel stable|beta] [--json] [--download]
XGrid.Cli update download [--manifest <path> --signature <path>]
XGrid.Cli update verify --manifest <path> --signature <path>
XGrid.Cli update status
XGrid.Cli update skip <version>
XGrid.Cli update channel stable|beta
```

The CLI uses the same manifest, signature and trust rules as the shell.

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
| Update preferences and last check | Yes |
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

The automatic staged install and rollback path is being delivered in stages.
Windows and macOS need a production signing/notarization identity before XGrid
may replace its own application folder; Linux AppImage replacement is validated
on the native release runners. Until then, opening the verified package is an
explicit action.

## More

- [Installation](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/installation.md)
- [Updating guide](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/updating.md)
- [Troubleshooting](Troubleshooting)
