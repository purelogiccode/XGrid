# Release notes

XGrid releases use semantic versions. The product version is defined once in
`Directory.Build.props`; every archive carries a `VERSION` file and the matching
notes.

| Version | Date | Summary |
| --- | --- | --- |
| [0.2.0](v0.2.0.md) | Next alpha | Native Windows and Linux ARM64 cores, Linux AppImages, `XGrid` executable name |
| [0.1.0](v0.1.0.md) | First alpha | Avalonia shell, XGrid core (xemu 0.8.139 lineage), real-time media, save states, Sega Chihiro |

## Reading the notes

- **Highlights** are the user-visible changes worth knowing before you update.
- **Known limitations** are still open in that build; the
  [Compatibility](../reference/compatibility.md) page tracks the current
  supported surface.
- **Downloads** lists the archives produced by the release tree. Windows and
  Linux x64/ARM64 frontend archives include the core; Linux also has x64 and
  ARM64 AppImages. macOS is deferred until a native core and launch test exist.

## Release process

See [Releasing](../development/releasing.md) for the build, verification,
signing and publication process.
