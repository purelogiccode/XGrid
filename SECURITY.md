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

## Update signing and recovery

Automatic updates trust two independent layers:

- an offline ECDSA P-256 release key whose public half is embedded in
  `src/XGrid.Diagnostics/UpdateManifest.cs`; the detached signature covers the
  exact manifest bytes and every package row has its own signature over RID,
  HTTPS URL, size, SHA-256 and package kind;
- the platform identity of the package: Authenticode for Windows installers
  and Developer ID signing plus notarization (Gatekeeper) for macOS bundles.
  When a Windows installer is unsigned, the signed manifest names the portable
  archive, which XGrid extracts itself after signed size and SHA-256
  verification. Linux AppImages are verified by signed size, SHA-256 and ELF
  validation before the atomic replacement.

When a release has no signed manifest, the older stable-channel fallback reads
the GitHub release and verifies the package against its published checksum file
before staging; the signed manifest remains the preferred path.

Clients accept a manifest signed by any key embedded in
`src/XGrid.Diagnostics/UpdateManifest.cs` (current and legacy rotation keys).

Clients reject a manifest with a bad or missing signature, a package whose
size or SHA-256 differs, a wrong channel, a manifest below its
`minimumVersion`, and a staged package that is not newer than the running
version. A rejected manifest is cached by its SHA-256 and public-key
fingerprint so the same bytes are not fetched again.

The private key is never stored in the repository; releases read it from the
`XGRID_UPDATE_SIGNING_KEY` secret or an offline PEM file, and the release
workflow fails if the secret is absent. Rotate by generating a new key,
embedding its public key in `UpdateSigningKeys.PublicKeyPem`, keeping the old
key in `UpdateSigningKeys.LegacyPublicKeyPem`, shipping that release, and only
then signing manifests with the new key. Keep the old public key until old
supported releases are outside the update window. If the key is lost, recover
with a release signed by a still-trusted key or a manual install; an invalid
signature never bypasses verification. The full client behavior, trust model
and rollback path are documented in
[`docs/getting-started/updating.md`](docs/getting-started/updating.md).

## Supported versions

Security fixes target the latest release and the current development branch. There
is no long-term support for older alpha releases.

## Disclosure

Please allow time for a fix and a coordinated release before publishing details.
Credit will be given unless you ask to remain anonymous.
