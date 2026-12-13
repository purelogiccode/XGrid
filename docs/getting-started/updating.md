# Updating XGrid

XGrid is portable: an update replaces the application folder, not your data,
firmware or game images. The shell checks a signed release manifest in the
background and never installs anything silently.

## Automatic check

After the main window opens, XGrid checks the signed manifest for the selected
channel at most once per day:

- **No update:** the check ends quietly and the Activity log records the result.
- **Newer version:** a prompt shows the running and available versions.
- **No network or a metered connection:** an automatic check is skipped and
  retried later. **Check now** in Settings → Updates always asks.
- **No signed manifest yet:** XGrid falls back to the read-only GitHub release
  check, so older releases still notify you.

The last check, result and staged package are recorded in
`%LOCALAPPDATA%\XGrid\updates\update-state.json` (the platform local
application-data folder on Linux and macOS). The same file is used by the
command-line interface.

## Signed manifest

Each release can publish `update-manifest.json` and its detached
`update-manifest.json.sig` beside the packages. The manifest lists the channel,
version, release-notes page, minimum version and one package per runtime
identifier:

```json
{
  "schema": 1,
  "channel": "stable",
  "version": "0.7.0",
  "releaseNotesUrl": "https://github.com/purelogiccode/XGrid/releases/tag/v0.7.0",
  "publishedUtc": "2026-12-13T00:00:00Z",
  "assets": [
    {
      "rid": "win-x64",
      "url": "https://github.com/purelogiccode/XGrid/releases/download/v0.7.0/XGrid-Setup-win-x64.exe",
      "size": 123456789,
      "sha256": "…",
      "installerKind": "installer",
      "signature": "…"
    }
  ]
}
```

The manifest is signed with an ECDSA P-256 release key; only the public key is
embedded in XGrid. Every package row is signed separately over its RID, URL,
size, SHA-256 and package kind. XGrid refuses a manifest whose detached
signature or package signatures do not match, and it records the rejected
manifest hash so the same bytes are not retried. A downgrade, a wrong channel
or a version below `minimumVersion` is refused.

The private key is never committed. Store it offline and as the
`XGRID_UPDATE_SIGNING_KEY` release secret (base64 of the PKCS#8 PEM).
`scripts/update-signing-key.ps1` generates or inspects the key;
`scripts/update-manifest.ps1` signs a packaged tree. The release workflow runs
the manifest step after every package gate passes. If the secret is not
configured, the release omits the manifest and clients use the GitHub fallback
until a signed release is published.

## Download from the app

**Download update** retrieves the installer, AppImage or DMG that matches the
running platform:

1. XGrid downloads the package from the signed manifest to
   `%LOCALAPPDATA%\XGrid\updates\<version>\`.
2. It checks the exact signed size and SHA-256. A missing file, a size mismatch
   or a different hash deletes the partial download and retries a bounded
   number of times.
3. Only a verified file is offered: **Run installer**, **Open disk image** or
   **Show download folder**.

XGrid does not run a downloaded installer or archive from the download folder
without consent. The Settings → Updates and About pages show the channel, last
check, available version, verified package and the failure reason when a check
or download fails.

## Skip a version

Choose **Skip this version** in the prompt, or run `XGrid.Cli update skip <version>`.
XGrid hides that version until a newer release is published. Changing the
channel or choosing **Check now** does not clear the skip; publish a newer
version or remove `skippedVersion` from the update state file.

## Settings and command line

Settings → Updates controls the channel (`stable` or `beta`), the startup check
and the automatic download. The About page shows the same status and a
**Check now** action. The command line shares the manifest and the trust rules:

```powershell
XGrid.Cli update check
XGrid.Cli update check --channel beta --json
XGrid.Cli update download
XGrid.Cli update verify --manifest dist/update-manifest.json --signature dist/update-manifest.json.sig
XGrid.Cli update status
XGrid.Cli update skip 0.7.0
XGrid.Cli update channel beta
```

`update check` exits 0 for an available release or an up-to-date build and 1
for a failed or untrusted check. `update download` writes the verified path and
SHA-256, or the failure reason.

## Applying an update

The verified package is staged; opening it is still explicit. The automatic
staged install and rollback path is being delivered in stages: Windows and
macOS need a production signing/notarization identity before XGrid may replace
its own application folder, and Linux AppImage replacement is validated on the
native release runners. Until then:

1. Close XGrid and wait for the core to stop.
2. Run the verified installer or open the verified disk image/AppImage.
3. Keep the previous application folder until the new build has booted a title.

An update never runs while a game, recording or save-state write is in flight.

## What survives an update

| Item | Location | Survives? |
| --- | --- | --- |
| Settings | `<data>/settings.json` | Yes |
| Update preferences and last check | `%LOCALAPPDATA%\XGrid\updates\update-state.json` | Yes |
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

1. Check the archive checksum and the signed manifest.
2. Check the platform notes for SmartScreen, Gatekeeper or the Unix execute bit.
3. Read the first error in the Activity log or the rolling log.
4. Reinstall the previous build if the core cannot start.

See [Installation](installation.md) and
[Troubleshooting](../reference/troubleshooting.md).
