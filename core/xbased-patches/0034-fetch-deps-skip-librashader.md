# 0034 - Allow the dependency fetch to skip the optional librashader build

- Base: xbased 1.4.10 (`References2/xbased-1.4.10`, GPL-3.0-or-later)
- Component: `core/xbased/tools/fetch_deps.sh`
- Host integration: `scripts/build-native-xbased.sh`, `.github/workflows/ci.yml`
- Reason: `fetch_deps.sh` builds the optional librashader runtime with Cargo
  whenever Cargo is found. A CI or local build that only needs the core and its
  host tests should not spend several minutes compiling the optional shader
  runtime just because a Rust toolchain happens to be installed on the runner.

## Change

- When `XBASED_SKIP_LIBRASHADER=1`, print that librashader was skipped and
  leave the required pinned dependency checkouts untouched. Without the
  variable the existing download/build/up-to-date behavior is unchanged.
- `scripts/build-native-xbased.sh --no-librashader` sets the variable for its
  dependency fetch; the Linux CI job uses it for the core test build.

No core runtime behavior changes; builds that want the shader runtime still
fetch or build it normally.
