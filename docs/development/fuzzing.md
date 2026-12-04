# Parser fuzzing

`test-xgrid-fuzz` feeds mutated XBE, XDVDFS and FATX images through the core's
media parsers. It needs no firmware, disc image, GPU or audio endpoint, so it
runs in the normal native unit suite.

## What it covers

- the XBE header, certificate and section bounds
  (`xgrid_media_parse_xbe_headers`);
- XDVDFS volume descriptors, directory tables and the root-executable lookup;
- the FATX superblock, allocation chains and directory entries.

The pass uses `xgrid_media_probe_stream()` and `xgrid_media_browse_stream()`
with an in-memory reader, which is the same interface the block drivers feed.
The parser therefore sees exactly the bytes a disc image or memory-unit image
would produce.

## Running it

The short pass is part of the unit suite:

```powershell
pwsh -File scripts/native-test.ps1
```

or, after a native build:

```powershell
xemu/build/tests/unit/test-xgrid-fuzz.exe --tap -k
```

A long pass changes only the iteration count:

```powershell
$env:XGRID_FUZZ_ITERATIONS = '200000'
xemu/build/tests/unit/test-xgrid-fuzz.exe --tap -k
```

Other controls:

| Variable | Meaning |
| --- | --- |
| `XGRID_FUZZ_SEED` | Start a different deterministic sequence. |
| `XGRID_FUZZ_REPLAY` | Run one saved input and nothing else. |
| `XGRID_FUZZ_ITERATIONS` | Number of mutated inputs (default 2000). |

## When a pass fails

The input that was running is written to
`%TEMP%\xgrid-fuzz-current.bin` (or `$TMPDIR/xgrid-fuzz-current.bin`), and
`xgrid-fuzz-last.txt` records the seed, iteration and size. Copy the input to
`xemu/tests/unit/fuzz-corpus/` with a `.bin` name; the unit pass replays every
saved input before it mutates, so the crash becomes a regression case.

Replay one file directly:

```powershell
$env:XGRID_FUZZ_REPLAY = 'xemu/tests/unit/fuzz-corpus/2026-12-xdvdfs-tree.bin'
xemu/build/tests/unit/test-xgrid-fuzz.exe --tap -k
```

## Scope

The block-backed ZAR, CHD and CCI parsers are not part of this pass yet: they
need a temporary image and the block graph. The control-line parser is still
inside its dispatcher and is not fuzzed in isolation. The pass is
deterministic, so a failure can always be reproduced from the seed and
iteration.
