# Parser fuzzing

XGrid has three deterministic fuzz passes over the core's hostile-input
surface. They need no firmware, disc image, GPU or audio endpoint, so the short
pass runs in the normal native unit suite and the long pass runs nightly.

## Targets

| Test | Covers |
| --- | --- |
| `test-xgrid-fuzz` | XBE header, certificate and section bounds; XDVDFS descriptors, directory tables and root lookup; FATX superblock, chains and directory entries. |
| `test-xgrid-fuzz-block` | ZArchive file trees and entry tables; CHD headers and hunk maps; CCI headers, indexes and sectors. Each input is opened through the block graph, read and browsed through the media layer. |
| `test-xgrid-control-parse` | The shell control-line grammar: token counts, command ids, numeric ranges, base64 paths and names, and 50,000 mutated lines per run. |

The media pass feeds the parsers through an in-memory reader, which is the same
interface the block drivers use. The container pass drives the real
`xgridzar`, `xgridchd` and `xgridcci` drivers with generated seeds, so the
vendored decoder and the XGrid adapter are exercised together. The control
parser is separate from the socket transport and the command registry, so the
grammar is tested without starting a core.

## Running it

The short pass is part of the unit suite:

```powershell
pwsh -File scripts/native-test.ps1
```

```bash
bash scripts/native-test.sh
```

A long pass runs the same tests with more inputs:

```powershell
pwsh -File scripts/native-fuzz.ps1
```

```bash
bash scripts/native-fuzz.sh
```

Both scripts default to 20,000 media inputs and 2,000 container inputs per
target. Override them with `-MediaIterations` / `-ContainerIterations` or
`XGRID_FUZZ_ITERATIONS` / `XGRID_FUZZ_BLOCK_ITERATIONS`. CI runs the long pass
on the nightly and manual schedules.

After a native build, one test can also be run directly:

```powershell
core/build/tests/unit/test-xgrid-fuzz.exe --tap -k
core/build/tests/unit/test-xgrid-fuzz-block.exe --tap -k
core/build/tests/unit/test-xgrid-control-parse.exe --tap -k
```

## Controls

| Variable | Meaning |
| --- | --- |
| `XGRID_FUZZ_SEED` | Start a different deterministic media sequence. |
| `XGRID_FUZZ_REPLAY` | Run one saved media input and nothing else. |
| `XGRID_FUZZ_ITERATIONS` | Number of mutated media inputs (default 2000). |
| `XGRID_FUZZ_BLOCK_SEED` | Start a different deterministic container sequence. |
| `XGRID_FUZZ_BLOCK_REPLAY` | Run one saved container input. |
| `XGRID_FUZZ_BLOCK_TARGET` | Target for a replay: `zar-tree`, `zar-entry`, `chd` or `cci`. Defaults to `zar-tree`. |
| `XGRID_FUZZ_BLOCK_ITERATIONS` | Mutated inputs per container target (default 120). |

## When a pass fails

The input that was running is written to the system temp folder:
`xgrid-fuzz-current.bin` for the media pass, `xgrid-fuzz-block-current.bin` for
the container pass. The matching `*-last.txt` records the seed, iteration,
size and container target. Copy the input to `core/tests/unit/fuzz-corpus/`
with a `.bin` name; the media pass replays every saved input before it mutates,
so the crash becomes a regression case.

Replay one file directly:

```powershell
$env:XGRID_FUZZ_REPLAY = 'core/tests/unit/fuzz-corpus/2026-12-xdvdfs-tree.bin'
core/build/tests/unit/test-xgrid-fuzz.exe --tap -k

$env:XGRID_FUZZ_BLOCK_REPLAY = 'core/tests/unit/fuzz-corpus/2026-12-zar-tree.bin'
$env:XGRID_FUZZ_BLOCK_TARGET = 'zar-tree'
core/build/tests/unit/test-xgrid-fuzz-block.exe --tap -k
```

The container pass generates its seeds at run time, so the repository stores no
image data. A rejected container header must close the driver's file handle;
the pass rewrites the same path after every open, which catches a leaked handle
on Windows.

## Scope

The container pass follows the XGrid adapters and the vendored libchdr/libcci
decoders they call. The control parser is fuzzed on its own; the socket framing,
the HTTP transport and the command handlers remain covered by their dedicated
tests. The passes are deterministic, so a failure can always be reproduced from
the seed and iteration.
