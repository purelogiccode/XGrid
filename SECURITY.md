# Security policy

XGrid processes untrusted game images, executables, firmware and media supplied
by the user. Treat all input as hostile.

## Reporting a vulnerability

Open a **private security advisory** on the repository (Security → Advisories) or
contact the maintainers privately. Do not file a public issue for a
vulnerability.

Include:

- a description of the issue;
- reproduction steps or a minimal file;
- the affected component (shell, core, media driver, packaging);
- the XGrid version and platform;
- any crash address or log excerpt that helps.

## Scope

- Host memory-safety issues reachable from guest input (XBE, XDVDFS, FATX, ISO,
  CHD, ZAR, NV2A command streams).
- Unbounded allocation, integer overflow or infinite loops triggered by malformed
  images.
- Guest-to-host escape (file-system access, code execution, path traversal).
- Vulnerabilities in the packaged runtime libraries that XGrid redistributes.
- Supply-chain issues in the build or release scripts.

## Non-goals

- Guest crashes, hangs or incorrect emulation that only affect the emulated Xbox
  are bugs, not security issues. Report them through the normal issue tracker.
- Firmware or game images you do not have the right to use.
- Unsupported Linux/macOS core configurations.

## Update verification and recovery

XGrid uses a simple GitHub Releases update mechanism with no signing key or
signed manifest:

- the GitHub Releases API over HTTPS selects the latest stable release (or the
  latest pre-release for the beta channel) and its asset list;
- the downloaded package is verified against the release's published
  `SHA256SUMS-<rid>.txt` / `SHA256SUMS.txt` and the asset size reported by
  GitHub before it is staged;
- Windows automatic updates use the portable archive, which XGrid extracts
  itself after verification; XGrid never launches an unsigned installer. macOS
  automatic install accepts only a Developer ID signed, notarized bundle
  accepted by Gatekeeper. Linux AppImages are verified by SHA-256 and ELF
  validation before atomic replacement.

Clients reject a package whose size or SHA-256 differs from the published
checksum, a wrong channel, a release that is not newer than the running build,
and a staged package that fails the same checks immediately before it is
applied. Update state, staged files, rollback backups and startup handshakes
stay local under `XGrid/updates/`; a failed startup restores the previous
version. The full client behavior and rollback path are documented in
[`docs/getting-started/updating.md`](docs/getting-started/updating.md).

## Supported versions

Security fixes target the latest release and the current development branch. There
is no long-term support for older alpha releases.

## Disclosure

Please allow time for a fix and a coordinated release before publishing details.
Credit will be given unless you ask to remain anonymous.
