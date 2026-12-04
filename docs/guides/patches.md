# Per-title patches

Per-title patches are optional, user-supplied JSON files that write a few bytes
into the emulated Xbox's RAM when a matching game starts. They are useful for
community widescreen, frame-rate, letterbox and debug-menu fixes.

XGrid does not ship game-specific patches and does not download them. A patch
file is ordinary data in your own data folder; you are responsible for the
addresses and bytes it contains.

## Folder

Patch files live in:

```text
<data>/patches/*.json
```

Open **Settings > Titles > Patches folder**, or open the folder from the
data-folder layout. Each `.json` file describes one patch. Files are read at
launch; edit or add one and start the game again.

## File format

```json
{
  "titleId": "4D530002",
  "version": "1.0.0.0",
  "name": "Example widescreen fix",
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
| `name` | No | Display name for the Activity log. The file name is used when omitted. |
| `writes` | Yes | One or more address/byte writes. |

Write rules:

- `address` is a guest **physical** RAM address as hex, for example
  `"0x00100000"`.
- `bytes` is hex with optional spaces, commas, dashes or colons. It must contain
  a whole number of bytes.
- One write is limited to 1 MiB and one file to 4 MiB in total.
- Writes run in file order. A failed write stops the remaining writes.
- The core rejects ranges outside guest RAM. MMIO and device windows are not
  reachable.

## Matching and timing

A patch is selected by the XBE certificate title id and, when given, its
certificate version. The certificate title id is the same identity used by the
library and by `title:XXXXXXXX` overrides. `xgrid xbe info --file <path>` prints
the title id and raw version.

The shell waits until the running core reports the matching title and has
presented about 60 frames, then applies the writes once. If the library cannot
inspect an image (for example a format without an XBE reader), the core's
reported title id is used for matching; version-specific files then need an
inspectable image. Patches work in both hosting modes: the shell writes through
the core's memory API, which is local in-process and chunked over the control
channel in a separate process. A title that rewrites the patched area later can
be restarted to apply the patch again.

## Safety

- Keep a backup of your settings and use patch files from a source you trust.
- A wrong address or byte can crash or corrupt a game. Remove the file and
  restart to disable it.
- XGrid logs the file name, match result and any failed write in Activity.
- A malformed file is skipped; other valid patch files still load.

## Checking a title

```powershell
xgrid xbe info --file "D:\Games\Halo.iso"
```

The command prints `TitleId=0x...` and `Version=0x...`. The library's game
details show the title id for disc images the shell can inspect.

See [Settings](settings.md) for the **Apply patches** switch and
[Data folders](../reference/data-folders.md) for the folder layout.
