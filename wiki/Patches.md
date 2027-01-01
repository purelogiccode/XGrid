# Per-title patches

Per-title patches are optional JSON files that write a few bytes into the
emulated Xbox's RAM when a matching game starts. They are useful for community
widescreen, frame-rate, letterbox and debug-menu fixes.

XGrid does not bundle or download game patches. You supply the file, the
address and the bytes. An optional signed catalog in `patches/catalog/` can
expose verified community patches and recommended settings on a game's
information panel; local patch files remain first-class.

## Folder

```text
<data>/patches/*.json
```

Open **Settings > Titles > Patches folder**, the **Patches** page, or the library
context menu's **Manage patches**. Add or edit a file and apply it on the next
launch or with **Apply now**.

## File format

```json
{
  "titleId": "4D530002",
  "version": "1.0.0.0",
  "name": "Example widescreen fix",
  "author": "Example author",
  "description": "Widescreen and frame-rate fix",
  "notes": "Requires the NTSC-U image",
  "enabled": true,
  "order": 10,
  "writes": [
    { "address": "0x00100000", "bytes": "C3 90" }
  ]
}
```

| Field | Required | Meaning |
| --- | --- | --- |
| `titleId` | Yes | XBE certificate title id, eight hex digits. `0x` and a `title:` prefix are accepted. |
| `version` | No | Certificate version. Omit or use `"any"` for all versions. Dotted bytes or the raw `0x...` value from `xgrid xbe info` is accepted. |
| `name` | No | Name shown in Activity and the patch manager. |
| `author` | No | Optional author shown in the manager. |
| `description` | No | Optional description shown in the manager. |
| `notes` | No | Optional notes shown in the manager. |
| `enabled` | No | Default enabled state; defaults to `true`. The manager stores a per-file override, so toggling never rewrites this file. |
| `order` | No | Apply order, lowest first; defaults to `0`. Equal values use the file name. |
| `writes` | Yes | Guest physical address and hex bytes. Spaces, commas, dashes and colons are ignored. |

One write is limited to 1 MiB and one file to 4 MiB. Writes run in order and
stop at the first failure. The core rejects addresses outside RAM; MMIO and
device windows cannot be reached.

## Patch manager

The **Patches** page groups files by title and shows the file name, version,
author, description, notes, write count, apply order and conflict status. Each
file has its own toggle. **Apply now** applies the enabled, conflict-free patches
to the running title. The global **Apply patches at launch** switch gates
automatic application; per-file toggles decide which files run. **Apply now**
still works when the launch switch is off. With Core2's in-process title
changes, the matching title's patches are also loaded for a disc launched from
the guest dashboard or a relaunch, and the pending set is cleared on dashboard
return.

Toggles live in `<data>/xemu/xgrid-patches.json`, keyed by file name. A patch edit
does not reset its toggle, and a corrupt sidecar falls back to each file's
`enabled` default.

The manager detects duplicate names, identical write sets and overlapping ranges
that write different bytes. A conflict is explained and every involved file is
skipped until you disable one; XGrid never chooses a winner. Identical bytes in
an overlapping range are allowed.

## Signed catalog

A game's information panel has a **Signed patch catalog** section. It is
optional and offline-safe: without `patches/catalog/catalog.json` it shows no
entries and local patches continue to work.

```text
<data>/patches/catalog/
  catalog.json
  catalog.json.sig
  patches/
    halo-widescreen.json
```

- `catalog.json` is schema version `1` with `catalogVersion`, optional
  `publishedUtc`, and `entries`. Each entry has `id`, `titleId`, optional
  `version`, `title`, `author`, `license`, optional `compatibilityNotes`,
  optional `recommendedSettings` (the `settings.json` per-title override
  shape, including a per-title `core`), and optional `patches`.
- `catalog.json.sig` is the base64 ECDSA P-256/SHA-256 detached signature of
  the exact manifest bytes against the embedded patch-catalog key.
- Each `patches` item has a relative `file` path inside the catalog folder,
  its `sha256`, and a base64 detached signature of the exact patch file bytes.
- A bad or missing manifest signature rejects the catalog; a tampered or
  unsigned patch rejects its entry; unsafe relative paths are refused. Nothing
  rejected is applied silently.
- Enabling an entry is explicit from the title page. Recommended settings fill
  only fields not already set in that title's override; verified patches join
  the existing patch manager with a `Signed catalog` label and normal conflict
  detection. Enabling does not write into a running game.
- The applied record (`xemu/xgrid-patch-catalog.json`) stores the previous
  override and patch list; disabling the entry restores the previous override
  and removes its patches. If the signed catalog changes, a previously enabled
  entry is skipped until reviewed and enabled again.

## Cheat files and patches

The [Memory and cheats](Memory-Cheats) workbench stores per-title watch lists,
freeze toggles and scripted cheats under `cheats/<TITLEID>.json` in this same
JSON shape plus optional `label`/`frozen` fields and an optional `scripts`
array. The patch engine ignores the extra fields, so a cheat file with
`writes` copied to `patches/` is a valid one-shot patch; an all-scripts file
stays with the cheat VM. The workbench can also import patch/cheat files and
export frozen entries as a standard patch file.

## Community mods

Community `.ips`/`.JMP` patches and `mod.txt` + `files/` disc overlays live in
`mods/` and are applied by the core when a disc opens. See
[Community mods](Community-Mods).

## Matching

A patch runs after the core reports the matching title id and about 60 presented
frames. If the shell cannot inspect the image, the core's reported title id is
used; version-specific files then need an inspectable image. Guest memory is
reached through the core's local control channel. A title that rewrites the
patched area later can be restarted to apply the patch again.

Use a trusted patch source. A wrong byte can crash or corrupt a game. Malformed
files are skipped and reported in Activity; other valid patch files still load.

See [Settings](Settings) and [Data folders](Data-Folders).
