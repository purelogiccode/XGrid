# Per-title patches

Per-title patches are optional JSON files that write a few bytes into the
emulated Xbox's RAM when a matching game starts. They are useful for community
widescreen, frame-rate, letterbox and debug-menu fixes.

XGrid does not ship or download game patches. You supply the file, the address
and the bytes.

## Folder

```text
<data>/patches/*.json
```

Open **Settings > Titles > Patches folder**, add or edit a file, and start the
game again. Files are read at launch.

## File format

```json
{
  "titleId": "4D530002",
  "version": "1.0.0.0",
  "name": "Example widescreen fix",
  "writes": [
    { "address": "0x00100000", "bytes": "C3 90" }
  ]
}
```

| Field | Required | Meaning |
| --- | --- | --- |
| `titleId` | Yes | XBE certificate title id, eight hex digits. `0x` and a `title:` prefix are accepted. |
| `version` | No | Certificate version. Omit or use `"any"` for all versions. Dotted bytes or the raw `0x...` value from `xgrid xbe info` is accepted. |
| `name` | No | Name shown in Activity. |
| `writes` | Yes | Guest physical address and hex bytes. Spaces, commas, dashes and colons are ignored. |

One write is limited to 1 MiB and one file to 4 MiB. Writes run in file order
and stop at the first failure. The core rejects addresses outside RAM; MMIO and
device windows cannot be reached.

## Matching

A patch runs after the core reports the matching title id and about 60 presented
frames. If the shell cannot inspect the image, the core's reported title id is
used; version-specific files then need an inspectable image. It needs in-process
core hosting. The separate-process core has no memory control channel yet.
Remove the file and restart to disable it. A title that rewrites the patched
area later can be restarted to apply the patch again.

Use a trusted patch source. A wrong byte can crash or corrupt a game. Malformed
files are skipped and reported in Activity; other valid patch files still load.

See [Settings](Settings) and [Data folders](Data-Folders).
