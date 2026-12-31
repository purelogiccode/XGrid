# 0038 - Dashboard return handoff for in-process relaunch

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/ex.c`, `kernel/kernel.h`
- Host integration: `core/xgrid2/xgrid_main.c`, `core/xgrid2/xgrid2_session.c/.h`,
  `core/xgrid2/xgrid2_cli.c/.h`, `scripts/build-native-xbased.ps1`,
  `scripts/build-native-xbased.sh`
- Reason: xbased stops a run when a title calls `HalReturnToFirmware` without a
  relaunch target, because its own front end handles returning to the
  dashboard. Core2 keeps the console process alive, so it needs to tell that
  case apart from a console shutdown or SMC reset and boot the dashboard again
  in the same process. Guest relaunches through `XLaunchNewImage` and quick
  reboot already had a launch-page handoff; the host now consumes that handoff
  in-process instead of closing.

## Change

- Added `nc_ex_returned_to_dashboard()` and a per-run flag in `ex.c`. The flag
  is set by `HalReturnToFirmware` when the run ends without a relaunch launch
  page and is cleared by `nc_ex_end`, so it is not part of any saved-state
  format.
- Core2 adds `--dashboard` (with the `none` disc positional, matching xbased's
  `dash` option) to boot `Partition2/xboxdash.xbe` with an empty tray, and
  `--dashboard` cannot be combined with a real disc image. The shell maps an
  empty disc path to `--dashboard none` when the manifest lists `dashboard`.
- Core2 keeps its window, presenter, cache drives and memory-unit working
  folder across a guest relaunch. On a guest relaunch it tears the run down
  with `nc_core_end(&g_core, true)` to preserve xbased's launch page and kept
  memory, opens the currently inserted disc for the next run, sets
  `nc_core_set_relaunch(true)`, and boots again. On a firmware return it tears
  down without a handoff and boots the dashboard again, attaching the inserted
  disc if one is in the tray. A guest disc insert through the existing live
  `DISC LOAD` path is therefore available to the relaunched title.
- `core/xgrid2/xgrid2_session.c/.h` holds the pure run-end decision used by the
  main loop: host stop/fatal error ends the session, a relaunch handoff wins
  over a dashboard return, and a normal guest quit closes the session. The
  host and shell tests cover the CLI, launch-argument mapping, validation and
  the dashboard feature gate.

No saved-state or guest-visible disc format is changed.
