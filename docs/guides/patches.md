# Per-title patches

Per-title patches are optional, user-supplied JSON files that write a few bytes
into the emulated Xbox's RAM when a matching game starts. They are useful for
community widescreen, frame-rate, letterbox and debug-menu fixes.

XGrid does not bundle game-specific patches and does not download them. A patch
file is ordinary data in your own data folder; you are responsible for the
addresses and bytes it contains. An optional signed catalog can be placed in
`patches/catalog/` to make verified community patches and recommended settings
discoverable on the title page; user-supplied patch files remain first-class.

## Folder

Patch files live in:

```text
<data>/patches/*.json
```

Open **Settings > Titles > Patches folder**, the **Patches** page in the
sidebar, or the library context menu's **Manage patches**. Each `.json` file
describes one patch. Files are read whenever the patch manager or a launch
needs them.

## File format

```json
{
  "titleId": "4D530002",
  "version": "1.0.0.0",
  "name": "Example widescreen fix",
  "author": "Example author",
  "description": "Widescreen and frame-rate fix for the retail disc",
  "notes": "Requires the NTSC-U image",
  "enabled": true,
  "order": 10,
  "writes": [
    { "address": "0x00100000", "bytes": "C3 90" },
    { "address": "0x00123456", "bytes": "01,02,03,04" }
  ]
}
```

| Field | Required | Meaning |
| --- | --- | --- |
| `titleId` | Yes | The XBE certificate title id. Eight hex digits; `0x` and a `title:` prefix are accepted. |
| `version` | No | XBE certificate version. Omit it or use `"any"` to match every version. A dotted value (`major.minor.build.revision`, each 0-255) or the raw `0x...` value printed by `xgrid xbe info` is accepted. |
| `name` | No | Display name for the Activity log and patch manager. The file name is used when omitted. |
| `author` | No | Optional author shown in the patch manager. |
| `description` | No | Optional description shown in the patch manager. |
| `notes` | No | Optional free-form notes shown in the patch manager. |
| `enabled` | No | Default enabled state; defaults to `true`. The patch manager stores a per-file override in `xemu/xgrid-patches.json`, so toggling never rewrites this file. |
| `order` | No | Apply order, lowest first; defaults to `0`. Equal values use the file name as a tie-breaker. |
| `writes` | Yes | One or more address/byte writes. |

Write rules:

- `address` is a guest **physical** RAM address as hex, for example
  `"0x00100000"`.
- `bytes` is hex with optional spaces, commas, dashes or colons. It must contain
  a whole number of bytes.
- One write is limited to 1 MiB and one file to 4 MiB in total.
- Writes run in `order` then file-name order. A failed write stops the remaining
  writes.

## Patch manager

The **Patches** page groups files by title and shows the file name, version,
author, description, notes, write count, apply order and conflict status. Each
file has its own toggle. **Apply now** applies the enabled, conflict-free
patches to the running title immediately. **Open folder** opens the patches
folder.

The global **Apply patches at launch** switch in Settings > Titles gates
automatic application when a game starts. The per-file toggles decide which
enabled files run. **Apply now** is an explicit manual action and still works
when the launch switch is off. With Core2's in-process title changes, the
matching title's patch files are also loaded for a disc launched from the guest
dashboard or a title that relaunches itself, and the pending set is cleared
when the dashboard returns.

Toggles are saved in:

```text
<data>/xemu/xgrid-patches.json
```

The sidecar is keyed by patch file name, so an edit to the patch body does not
reset its toggle, and a corrupt sidecar falls back to each file's `enabled`
default. If the sidecar cannot be written, the toggle is refused with an
Activity warning.

## Conflicts

The manager compares patches that can run together (same title and overlapping
version, including wildcard versions) and reports:

- two files using the same display name;
- two files with identical write sets;
- overlapping address ranges that write different bytes.

A conflict is **never resolved automatically**. Every involved patch is shown
with the explanation and skipped until you disable one. Overlapping ranges that
write the same bytes are allowed. A file that is disabled or has a conflict is
not applied by launch or by **Apply now**.

## Signed patch catalog

The **Signed patch catalog** section on a game's information panel lists
verified catalog entries targeting that XBE title id and certificate version.
The catalog is optional and works offline: a missing catalog leaves user patch
files unchanged and creates no errors.

Catalog files live in:

```text
<data>/patches/catalog/
  catalog.json
  catalog.json.sig
  patches/
    halo-widescreen.json
```

`catalog.json` is a versioned manifest. `catalog.json.sig` is the base64
ECDSA P-256/SHA-256 detached signature of the exact `catalog.json` bytes,
verifying against the embedded patch-catalog key. Each patch reference also
carries its own base64 detached signature of the exact patch file bytes and
its SHA-256. Unknown keys are ignored; upper/lower hex SHA-256 is accepted.

```json
{
  "schema": 1,
  "catalogVersion": "2026.12.18",
  "publishedUtc": "2026-12-18T00:00:00Z",
  "entries": [
    {
      "id": "halo-widescreen",
      "titleId": "4D530002",
      "version": "1.2.3.4",
      "title": "Halo: Combat Evolved",
      "author": "Community catalog",
      "license": "CC0-1.0",
      "compatibilityNotes": "NTSC-U retail disc; keep a backup before applying.",
      "recommendedSettings": {
        "renderer": "VULKAN",
        "graphics": {
          "surfaceScale": 2,
          "aspectRatio": "16x9"
        }
      },
      "patches": [
        {
          "file": "patches/halo-widescreen.json",
          "sha256": "<64 hex digits>",
          "signature": "<base64 detached signature>"
        }
      ]
    }
  ]
}
```

| Field | Required | Meaning |
| --- | --- | --- |
| `schema` | Yes | Manifest schema; this build accepts `1`. |
| `catalogVersion` | Yes | Publisher version label (1-64 characters). |
| `publishedUtc` | No | ISO-8601 publication timestamp. |
| `entries` | Yes | Catalog entries. Each entry needs `id`, `titleId`, `author` and `license`; `version` is optional (omit or `"any"` for all versions). |
| `entry.compatibilityNotes` | No | Compatibility notes or known issues shown on the title page. |
| `entry.recommendedSettings` | No | Per-title override delta using the same fields as `settings.json`'s `TitleOverrides` (`core`, `renderer`, `filter`, `ramMb`, `graphics`, `input`, etc.). |
| `entry.patches` | No | Verified patch files, each with `file` (relative to the catalog folder), `sha256` and `signature`. An entry must supply at least one patch or recommended settings. |

Verification rules:

- A missing or bad manifest signature rejects the whole catalog with a visible
  warning; an unsigned or tampered patch rejects its catalog entry.
- Patch paths must be relative and stay inside the catalog folder; paths that
  traverse symlinks or other reparse points are refused.
- Patch JSON uses the normal patch-file format and must match its entry's title
  id (and certificate version when both specify one).
- Rejected content is never applied silently. Catalog entries whose signed
  manifest changed after they were enabled are skipped with a warning until
  the entry is reviewed and enabled again.
- XGrid never downloads or bundles a catalog automatically; you provide the
  signed manifest and patch files.

Enabling an entry on the game's information panel is an explicit action. It
saves the recommended settings as the `title:XXXXXXXX` per-title override only
for fields not already set by you (existing per-title values win), and adds
the verified catalog patches to the existing patch manager. Catalog patches
show their `Signed catalog` source on the Patches page, follow the same apply
order and conflict rules, and run when the title starts if **Apply patches**
is enabled or through **Apply now**. Nothing is written into a running game
just by enabling an entry.

The applied record, including the previous per-title override and the patch
file list, is stored in:

```text
<data>/xemu/xgrid-patch-catalog.json
```

Disabling the entry undoes it: the previous per-title override is restored and
the catalog patches stop loading. User-supplied patch files are never modified.

## Matching and timing

A patch is selected by the XBE certificate title id and, when given, its
certificate version. The certificate title id is the same identity used by the
library and by `title:XXXXXXXX` overrides. `xgrid xbe info --file <path>` prints
the title id and raw version.

The shell waits until the running core reports the matching title and has
presented about 60 frames, then applies the enabled, conflict-free writes once.
If the library cannot inspect an image (for example a format without an XBE
reader), the core's reported title id is used for matching; version-specific
files then need an inspectable image. Patches write through the core's memory
API over the control channel. A title that rewrites the patched area later can
be restarted to apply the patch again.

## Safety

- Keep a backup of your settings and use patch files from a source you trust.
- A wrong address or byte can crash or corrupt a game. Disable the file in the
  patch manager—or disable a signed catalog entry on the game information
  panel—and restart to stop applying it.
- XGrid logs the file name, match result, conflicts and any failed write in
  Activity.
- A malformed file is skipped; other valid patch files still load.

## Cheat files and patches

The [Memory and cheats](memory-cheats.md) workbench stores watched addresses,
freeze toggles and scripted cheats under `cheats/<TITLEID>.json` using the same
top-level `titleId`/`version`/`name`/`writes` JSON shape plus optional
per-write `label` and `frozen` fields and an optional `scripts` array. The
patch engine ignores those extra fields, so a cheat file with `writes` copied
into `patches/` is also a valid one-shot patch; an all-scripts cheat file has
no patch writes and stays with the cheat VM. **Export frozen as patch...**
writes the standard patch format for frozen entries, and **Import patch or
cheat...** reads patch/cheat JSON into the watch and script lists.

## Community mods

Older `.ips`/`.JMP` patches and `mod.txt` + `files/` disc overlays are not
per-title JSON patches: they live under `<data>/mods/` and are applied by the
core while the disc opens. See [Community mods](community-mods.md) for the
formats and folder layout.

## Checking a title

```powershell
xgrid xbe info --file "D:\Games\Halo.iso"
```

The command prints `TitleId=0x...` and `Version=0x...`. The library's game
details show the title id for disc images the shell can inspect.

See [Settings](settings.md) for the **Apply patches at launch** switch and
[Data folders](../reference/data-folders.md) for the folder layout.
