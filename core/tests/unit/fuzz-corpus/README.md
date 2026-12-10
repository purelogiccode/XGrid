# Saved fuzz inputs

`test-xgrid-fuzz` replays every `*.bin` file in this folder before it starts
mutating, so a parser crash stays reproducible after the fix.

When the fuzz pass aborts, the input that was running is written to
`$TMPDIR/xgrid-fuzz-current.bin` (usually `%TEMP%` on Windows) and
`xgrid-fuzz-last.txt` records the seed, iteration and size. Copy the input here
with a short name, for example:

```powershell
Copy-Item (Join-Path $env:TEMP 'xgrid-fuzz-current.bin') `
    core/tests/unit/fuzz-corpus/2026-12-xdvdfs-tree.bin
```

Run the single input directly with:

```powershell
$env:XGRID_FUZZ_REPLAY = 'core/tests/unit/fuzz-corpus/2026-12-xdvdfs-tree.bin'
core/build/tests/unit/test-xgrid-fuzz.exe --tap -k
```

Never store firmware, disc images or other game data here; a fuzz input is a
small malformed parser sample.

The container pass keeps its generated seeds in memory and writes crash inputs
to `$TMPDIR/xgrid-fuzz-block-current.bin`. Replay one with
`XGRID_FUZZ_BLOCK_REPLAY` and `XGRID_FUZZ_BLOCK_TARGET`; only add a container
sample here when it is small and contains no game data.
