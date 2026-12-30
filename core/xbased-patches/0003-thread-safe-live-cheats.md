# 0003 - thread-safe live cheat commands

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/core/cheats.c`,
  `core/xbased/native/core/cheats.h`, `core/xbased/tests/hle/CMakeLists.txt`
- Reason: XGridCore2 exposes the XGrid `CHEAT CLEAR/ADD/LINE/SET` commands on
  top of xbased's native cheat engine. The shell uploads and toggles scripted
  cheats while a title is running, whereas xbased's original front end only
  loaded them from the boot manifest before the guest started.

## Change

- Added a mutex around the cheat engine state. `nc_cheat_add`, `nc_cheat_line`,
  `nc_cheat_set`, `nc_cheats_reset`, the query helpers and `nc_cheats_run` now
  serialize access so the control thread can add or toggle cheats while the
  guest CPU thread runs `nc_cheats_run` at a vblank.
- The query helpers read the state under the same mutex, and the header comment
  documents the live host commands.
- `test_cheats` now links `pthread`, matching the mutex the cheat engine uses,
  so the xbased HLE host test suite builds on Windows CLANG64 and Linux.
- No new dependencies or license changes.
