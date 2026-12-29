# Updating XGrid

XGrid is portable: an update replaces the application folder, not your data,
firmware or game images. The shell checks a signed release manifest in the
background and never installs anything silently. An explicit install keeps one
previous version and rolls back automatically when the new build fails to start.

## Automatic check

After the main window opens, XGrid checks the signed manifest for the selected
channel at most once per day:

- **No update:** the check ends quietly and the Activity log records the result.
- **Newer version:** a prompt shows the running and available versions and can
  download the verified package. Once it is staged, the prompt and Settings
  offer **Install now** or **Install on restart**.
- **No network or a metered connection:** an automatic check is skipped and
  retried later. **Check now** in Settings  Updates always asks.
- **No signed manifest yet:** XGrid falls back to the GitHub release check for
  stable builds, and **Check now** uses the same fallback. The verified package
  can be downloaded, staged and installed from that release. A missing manifest
  or failed check is retried on the next launch instead of waiting a full day.

The last check, result, staged package, pending startup handshake and rollback
record are stored in `%LOCALAPPDATA%\XGrid\updates\update-state.json` (the
platform local application-data folder on Linux and macOS). The same file is
used by the command-line interface. `XGRID_UPDATE_STATE_PATH` overrides the
state file for isolated tests and release gates.

## Signed manifest and trust model

Every release publishes `update-manifest.json` and its detached
`update-manifest.json.sig` beside the packages. The manifest lists the channel,
version, release-notes page, minimum version and one package per runtime
identifier:

```json
{
  "schema": 1,
  "channel": "stable",
  "version": "0.10.0",
  "releaseNotesUrl": "https://github.com/purelogiccode/XGrid/releases/tag/v0.10.0",
  "publishedUtc": "2026-12-29T00:00:00Z",
  "assets": [
    {
      "rid": "win-x64",
      "url": "https://github.com/purelogiccode/XGrid/releases/download/v0.10.0/XGrid-Setup-win-x64.exe",
      "size": 123456789,
      "sha256": ".",
      "installerKind": "installer",
      "signature": "."
    }
  ]
}
```

Trust is layered:

1. **Manifest signature.** `update-manifest.json.sig` is an ECDSA P-256
   signature over the exact manifest bytes. Only the public keys embedded in
   `src/XGrid.Diagnostics/UpdateManifest.cs` are trusted; the private key is
   offline and never committed.
2. **Package record signature.** Each package row is signed separately over its
   RID, HTTPS URL, size, SHA-256 and package kind. A tampered row fails even
   before the detached manifest signature is checked.
3. **Channel, minimum version and downgrade checks.** A manifest for the wrong
   channel, below `minimumVersion` or not newer than the running build is
   refused. A staged package is checked again for size, SHA-256 and a newer
   version immediately before it is applied, so a changed or downgraded file is
   never installed.
4. **Platform identity.** Windows automatic install runs an Authenticode-signed
   installer when the release has one. When the installer is unsigned, the
   manifest selects the signed portable archive instead and XGrid applies it
   itself after verifying the manifest, size and SHA-256; a manifest that points
   at an unsigned installer is refused. macOS automatic install accepts only a
   Developer ID signed, notarized application accepted by Gatekeeper. An ad-hoc
   macOS build is refused with a clear reason; use the manual disk image from
   the release page instead.
5. **Rejected manifests are cached.** A manifest whose signature failed is
   recorded by its SHA-256 and public-key fingerprint and is not retried until
   either the manifest bytes or the embedded key change.
6. **Data is out of scope.** The updater writes only the application install
   target and its own folder under the local application-data directory; it
   never writes inside the shell data folder, save-state store, memory cards or
   firmware/game folders.

The private key is stored offline and as the `XGRID_UPDATE_SIGNING_KEY` release
secret (base64 of the PKCS#8 PEM). `scripts/update-signing-key.ps1` generates or
inspects the key; `scripts/update-manifest.ps1` signs a packaged tree. The
release workflow runs the manifest step after every package gate passes and
fails if the signing secret is missing, so a published release always carries
a signed manifest. `scripts/update-manifest.ps1` selects the signed Windows
portable archive when the installer is unsigned, so automatic Windows updates
still work without an Authenticode certificate.

### Key rotation and recovery

Rotate the update key by generating a new ECDSA P-256 key, embedding the new
public key in `UpdateSigningKeys.PublicKeyPem`, keeping the old public key in
`UpdateSigningKeys.LegacyPublicKeyPem`, and shipping that build before signing
any manifest with the new private key. The verifier and the patch catalog try
every key in `UpdateSigningKeys.PublicKeyPems`. Keep the old key until every
supported version has the new key. Because rejected manifests are cached by
key fingerprint, a rotated build retries a previously rejected manifest once
with the new key. Signing the old manifest bytes again with a new key is not
enough: publish a new manifest with a newer publication time and version.
Recovery from a lost signing key needs a release signed with a still-trusted
key or a manual install from the release page; an untrusted manifest is never
accepted.

## Download from the app

**Download update** retrieves the installer, AppImage or DMG that matches the
running platform:

1. XGrid downloads the package from the signed manifest to
   `%LOCALAPPDATA%\XGrid\updates\<version>\`.
2. It checks the exact signed size and SHA-256. A missing file, a size mismatch
   or a different hash deletes the partial download and retries a bounded
   number of times.
3. Only a verified file is staged: **Install now**, **Install on restart**,
   **Open verified package** or **Show download folder** becomes available in
   the prompt, **Settings → Updates** and the About page.

By default the check and download run in the background, but installation asks
for consent. Enable **Install updates automatically** in Settings  Updates to
queue a verified staged update for the next normal exit without a prompt,
including verified portable archive packages. The shell updates the frontend
and core only together from the same signed package.

## Applying a staged update

Settings → Updates, the About page and the startup update prompt show the
staged package and offer:

- **Install now:** close XGrid, apply the staged package through a detached
  `XGrid.Cli` helper after the shell and core have exited, then start the new
  version.
- **Install on restart:** queue the staged package to install when XGrid next
  exits.
- **Cancel queued install:** remove the queued install-on-exit request.

The install action is refused while a game, video/input recording or save-state
write is in flight. A queued install waits for the process to exit, so the core
and recordings finish before files are replaced.

Each platform has its own apply path:

| Platform | Staged apply |
| --- | --- |
| Windows (`win-x64`, `win-arm64`) | A verified Authenticode-signed per-user installer runs `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /DIR=<install>` after the shell exits. When the release has no signing certificate, the signed manifest names the portable archive and XGrid extracts that bundle into the install folder instead. The previous install folder is copied to the rollback folder first. |
| Linux AppImage (`linux-x64`, `linux-arm64`) | The verified AppImage replaces the running AppImage file atomically on the same filesystem; the previous AppImage is kept for rollback. Portable `tar.gz` builds replace the folder only with explicit consent and only when it is writable. |
| macOS (`osx-arm64`) | The verified DMG is mounted read-only, its `XGrid.app` must pass `codesign --verify --deep --strict`, have a Developer ID team identifier and pass `spctl --assess`, then the `.app` bundle is replaced atomically. `~/Library` data stays outside the bundle. Ad-hoc or unnotarized builds are refused. |
| Development / read-only | A git checkout or read-only application folder is never replaced; XGrid directs you to the release page. |

## Rollback and safe mode

Before replacing the application, XGrid copies one previous version into
`XGrid/updates/rollback/<previous-version>/`. The applied version is marked
pending in the update state and must complete a startup handshake (the shell
main window becoming ready) before it is confirmed.

- **Failed startup handshake:** if the new version does not reach the handshake
  twice in a row, the next start restores the previous application before
  showing the shell, records the result as `rolled-back`, and keeps the latest
  user data by moving any data folder inside the install tree out and back
  rather than overwriting it.
- **First successful start:** the pending marker is cleared and the result is
  recorded as `confirmed`. The previous version backup remains for recovery
  until the next update replaces it.
- **Manual recovery:** close XGrid and run
  `XGrid.Cli update rollback`, or restore the folder from the rollback path
  recorded in `update-state.json`. Keep `settings.json`; the loader repairs
  values it does not know.

The previous version is always left runnable when an apply fails or is
interrupted: a failed installer, a failed archive extraction, a wrong hash or a
read-only target leaves the installed files untouched.

## Skip a version

Choose **Skip this version** in the prompt, or run `XGrid.Cli update skip <version>`.
XGrid hides that version until a newer release is published. Changing the
channel or choosing **Check now** does not clear the skip; publish a newer
version or remove `skippedVersion` from the update state file.

## Settings and command line

Settings  Updates controls the channel (`stable` or `beta`), the startup check,
automatic download and automatic staged install. The About page shows the same
status and a **Check now** action. The command line shares the manifest, state
and trust rules:

```powershell
XGrid.Cli update check
XGrid.Cli update check --channel beta --json
XGrid.Cli update download
XGrid.Cli update verify --manifest dist/update-manifest.json --signature dist/update-manifest.json.sig
XGrid.Cli update apply --restart --json
XGrid.Cli update rollback --restart --json
XGrid.Cli update status
XGrid.Cli update skip 0.8.0
XGrid.Cli update channel beta
```

`update check` exits 0 for an available release or an up-to-date build and 1
for a failed or untrusted check. `update download` writes the verified path and
SHA-256, or the failure reason. `update apply` verifies the staged size and
hash again, refuses a downgrade, keeps the previous version and supports
`--portable-consent`, `--install-dir`, `--install-file`, `--app-bundle`,
`--data-dir`, `--wait-pid` (used by the detached shell helper) and
`--running-version` (same-manifest release gates). `update rollback` restores a
pending previous version.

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

## Portable installs

Pass `--data-dir <path>` or set `XGRID_FRONTEND_DATA_DIR` to keep settings,
covers, screenshots and logs beside the application. The same folder can be
moved between machines with the same platform. Generated core files and caches
can be deleted and recreated. If a portable data folder lives inside the
application folder, the upgrader moves it aside during the atomic folder swap
and restores it afterwards so update data is not overwritten.

## If the update does not start

1. Check the archive checksum and the signed manifest.
2. Check the platform notes for SmartScreen, Gatekeeper or the Unix execute bit.
3. Read the first error in the Activity log or the rolling log.
4. Run `XGrid.Cli update status` to see the last update result and rollback
   backup, or reinstall the previous build if the core cannot start.

See [Installation](installation.md) and
[Troubleshooting](../reference/troubleshooting.md).
