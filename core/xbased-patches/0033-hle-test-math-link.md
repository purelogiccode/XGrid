# 0033 - Link the C math library for the HLE host tests on POSIX

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/tests/hle/CMakeLists.txt`
- Host integration: `.github/workflows/ci.yml`, `docs/development/building.md`
- Reason: Linux builds of the HLE host tests failed to link `test_calib` and
  `test_fit` because `pow`, `roundf`, `floorf` and `ceilf` live in libm on
  Unix-like hosts. The Windows CRT supplies them without a separate library.

## Change

- Link `hle_pure` publicly against `m` on non-Windows hosts, so every HLE test
  executable that includes the fit, calibration or other math-using sources
  resolves the C math library. Windows builds are unchanged.

No test behavior changes; the same 27 HLE host tests build and pass on Linux.
