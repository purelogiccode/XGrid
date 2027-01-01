# Updating XGrid

XGrid is portable. An update replaces the application folder, not your data,
firmware, HDD or games. The shell checks GitHub for a newer release at most
once per day, verifies the package size and SHA-256, and installs only the
version you choose unless automatic staged install is enabled.

## Automatic check

After the main window opens, XGrid checks the latest GitHub release for the
selected channel at most once per day. The release lists the version and one
package per platform with the published `SHA256SUMS` file. If a newer version
exists, the dialog offers **Download update**, **Open GitHub**,
**Skip this version** or **Later**; after a verified package is staged it offers
**Install now** and **Install on restart** as well.

The check is best-effort and never blocks startup. Offline and metered
connections skip the automatic check. A failed check is retried on the next
launch. Disable updates with `XGRID_DISABLE_UPDATE_CHECK=1`, or use
**Settings → Updates** to change the channel (`stable` or `beta`), run
**Check now**, or turn the startup check off. The beta channel follows the
latest GitHub pre-release. Set `XGRID_GITHUB_TOKEN` only to raise the GitHub API
rate limit.

## Download and install

**Download update** fetches the package for the running platform and writes it
to the platform local application-data folder in `XGrid/updates/<version>/`.
XGrid checks the published size and SHA-256, retries a failed download a bounded
number of times and deletes every failed partial file. After verification the
package is staged and Settings → Updates, About and the update prompt can start
installation:

- **Install now** closes XGrid, applies the staged package after the shell and
  core exit, and starts the new version;
- **Install on restart** queues the package to install when XGrid next exits;
- **Cancel queued install** removes the queued request in Settings → Updates;
- If the update state cannot be saved when cancelling a queued install, XGrid
  reports the failure and leaves the queued request in place;
- **Open verified package** still opens the installer or folder manually.

An update is never applied while a game, recording or save-state write is in
flight. Enabling **Install updates automatically** in Settings → Updates queues
the verified staged package (including a portable archive) for the next normal
exit without showing the prompt. The shell and core update together from the
same bundle. The update state (`update-state.json`), last check, staged package,
pending startup handshake and rollback record live beside the verified
downloads and are shared with `XGrid.Cli`.

## Platform rules

- **Windows:** automatic updates use the verified portable archive
  (`XGrid-win-x64.zip` / `XGrid-win-arm64.zip`) and replace the install folder
  after the shell exits. The updater never launches an unsigned installer.
- **Linux:** the verified AppImage replaces the AppImage file atomically and
  keeps the previous file for rollback. Portable `tar.gz` folders update only
  with explicit consent (or the **Install updates automatically** preference)
  and only when writable.
- **macOS:** the verified DMG is mounted read-only and its `.app` must be
  Developer ID signed and notarized (accepted by Gatekeeper). Ad-hoc builds are
  refused and can still be opened manually.
- **Development/read-only:** a git checkout or read-only folder is never
  replaced; download the release instead.

## Rollback

Before replacing the application, XGrid keeps one previous version under
`XGrid/updates/rollback/<previous-version>/`. The new version must complete its
startup handshake; if it fails to start twice in a row, the previous version is
restored automatically on the next start and the update result is recorded as
rolled back. Settings, save states and user data are never overwritten. Close
XGrid and run `XGrid.Cli update rollback` to restore a pending previous version
manually.

## Skip a version

Choose **Skip this version** in the prompt, or run
`XGrid.Cli update skip <version>`. XGrid hides that version until a newer
release is published.

## Command line

```text
XGrid.Cli update check [--channel stable|beta] [--json] [--download]
XGrid.Cli update download [--rid <rid>] [--json]
XGrid.Cli update apply [--restart] [--portable-consent] [--json]
XGrid.Cli update rollback [--restart] [--json]
XGrid.Cli update status
XGrid.Cli update skip <version>
XGrid.Cli update channel stable|beta
```

The CLI uses the same release, checksum, downgrade and rollback rules as the
shell.

## Manual update

1. Download the archive for your platform from Releases.
2. Verify the SHA-256 checksum published beside it.
3. Close XGrid.
4. Replace the application folder.
5. Start XGrid.

Keep `<data>/settings.json`, covers, screenshots, recordings, the HDD image and
its snapshot store. Save states live in the HDD image or its snapshot store, not
in the application folder.

## What survives

| Item | Survives |
| --- | --- |
| `settings.json` | Yes |
| Update preferences, staged package and rollback result | Yes |
| Local covers, screenshots and recordings | Yes |
| Online cover cache | Yes; safe to delete |
| Save states | Yes |
| BIOS, MCPX, EEPROM, HDD, games | Yes |
| Logs | Yes |

See [Data folders](Data-Folders) for the full map.

## More

- [Installation](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/installation.md)
- [Updating guide](https://github.com/purelogiccode/XGrid/blob/master/docs/getting-started/updating.md)
- [Troubleshooting](Troubleshooting)
