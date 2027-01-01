# 0041 - Stub xbdm pool and performance-counter imports

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/native/kernel/kernel.c`,
  `core/xbased/native/CMakeLists.txt`
- Tests: `core/xbased/tests/native/kernel/xbdm_test.c`
- Reason: NBA Inside Drive 2004 (USA) (Beta) is a development build that imports
  `xbdm.dll` ordinals 1 (`DmAllocatePool`), 2 (`DmAllocatePoolWithTag`), 9
  (`DmFreePool`) and 33 (`DmRegisterPerformanceCounter`). The debug monitor is
  absent, so the unresolved thunk fell through to the bad bytes at
  `0x80000000` and the first pool call crashed at `0x80000006`.

## Change

- `DmAllocatePool`, `DmAllocatePoolWithTag` and `DmFreePool` resolve directly
  to the kernel's `ExAllocatePool` (ordinal 14), `ExAllocatePoolWithTag`
  (ordinal 15) and `ExFreePool` (ordinal 17) entries; their stdcall shapes
  match, so callers get the same pool allocations and frees as the kernel.
- `DmRegisterPerformanceCounter` returns `0x02DB0000` and pops its three
  stdcall arguments (12 bytes), matching the caller's status check.
- `DmRegisterCommandProcessor` keeps its existing return stub.
- Add `xbdmtest` to the native host tests.

No debugger connection is emulated; only the imported calls a development
build needs during startup are satisfied. No saved-state or guest-visible
behavior changes beyond the previously trapping imports.
