# 0026 - Optional CPU clock cap

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/cpu/cpu_pace.c`,
  `core/xbased/native/cpu/cpu_pace.h`,
  `core/xbased/native/cpu/cpu_x86.cpp`,
  `core/xbased/native/CMakeLists.txt`
- Reason: Core2 had no equivalent of the shell's optional CPU clock cap
  (`perf.cpu_clock`), so Settings and per-title tuning could not offer the
  stock-733 MHz or 1.4 GHz modded-console instruction-issue cap for the
  secondary core.

## Change

- Added `native/cpu/cpu_pace.c` / `.h` (GPL-3.0-or-later, XGrid addition): a
  launch-time cap on guest instruction issue. The timing model charges 1.45
  Pentium III cycles per guest instruction (1977 ps at 733 MHz, 1035 ps at
  1.4 GHz), refills a 4096-instruction budget, waits for the wall-clock
  deadline when ahead, and drops excess debt beyond a 2 ms lag instead of
  accumulating it. Guest timers, the TSC and the reported CPU frequency are
  unchanged.
- `cpu_x86.cpp`:
  - `NcFrame` gains a `pace_budget` field; `NcCpu` stores the selected MHz and
    one `NcCpuPace` state. `nc_cpu_create` reads the process-wide setting and
    resets the state.
  - When a cap is selected, every translated block subtracts its guest
    instruction count from `pace_budget` at block entry while preserving the
    live host flags, committing the new budget only when the block fits. When
    the budget would go below zero it jumps to a new `s_pace` stub, which saves
    the guest state, waits/refills the budget on the vCPU thread (charging only
    instructions that actually ran), and dispatches the block again from its
    guest EIP. Blocks translated with the cap off contain no pace instructions.
  - The per-block immediate is patched after translation knows the block's
    instruction count. The `cputest` diagnostic target links `cpu_pace.c`.
- `native/CMakeLists.txt`: build `cpu_pace.c` into `xbased_native` (all CPU
  backends reserve the API; the x86-64 JIT is the Core2 product backend) and
  add it to `cputest`.
- `core/xgrid2/xgrid2_cli.c`, `xgrid2_cli.h`, `xgrid_main.c`: parse
  `--cpu-clock off|stock|boost`, call `nc_cpu_pace_set_mhz()` before the run,
  and log the active cap. The manifest (`scripts/build-native-xbased.ps1`)
  advertises `cpu-clock`.
- No new third-party dependencies or license changes. The pacing timing-model
  concept and heuristic were referenced from the GPL-2.0-compatible
  xemu-modern-gui fan fork; this uniform implementation is original and is
  covered by `XGridCore2HostTests` and xbased's JIT path.
