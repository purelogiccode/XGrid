# XGrid — agent notes

XGrid is one product: the native **xemu 0.8.139** core in `core/` plus the
**Avalonia** shell in `src/XGrid.Frontend.Avalonia`. The managed validation
projects in `src/XGrid.Core`, `src/XGrid.Cpu`, `src/XGrid.Nv2a`, etc. are a
**validation oracle**, not the product path.

Read:

- `docs/index.md` — product overview.
- `docs/reference/architecture.md` — shell/core split.
- `docs/development/building.md` — toolchain.
- `docs/development/quality-gates.md` — checks.
- `docs/legal/porting-policy.md` — provenance rules.

## Product rules

1. **Do not re-implement the emulator in the shell.** New emulation behavior
   belongs in `core/xgrid-core/` or an upstream patch.
2. **The core owns every emulated pixel.** The shell must never receive, copy,
   filter, overlay, scale or redraw the console picture. Presentation filters
   and the frame-rate/diagnostics overlays are core features selected through
   the core ABI or the launch environment; the core draws them itself and has
   no menus, dialogs or other user interface. Do not add a
   `WriteableBitmap`/`Image` frame canvas, a shell frame sink, a shell-drawn
   overlay, or any per-frame Avalonia dependency on the picture.
3. **Upstream edits are patches.** Record them in `core/xemu-patches/`; keep the
   original copyright/license notices.
4. **C# first for the shell.** P/Invoke is only for host APIs/OS facilities.
5. **No firmware or game data in git.** `data/`, HDD images, BIOS, EEPROM and
   games stay local.
6. **One logical change per commit.** Code, tests, docs and provenance together.
7. **Performance is a gate, not a later optimization.** Treat frame time, 1%
   low, first-frame time, startup, capture and input latency as product
   behavior. Measure before and after with `scripts/core-benchmark.ps1`, a
   fixed-scene cut or a focused trace; keep hot paths allocation-free; and do
   not merge a material regression. A feature that is correct but materially
   slower is not done.

## Build and gates

```powershell
dotnet restore XGrid.sln
dotnet build XGrid.sln -c Release --no-restore --nologo
dotnet test XGrid.sln -c Release --nologo --no-build
dotnet format XGrid.sln --no-restore --verify-no-changes
```

Native core (Windows + MSYS2 MINGW64):

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

Release tree:

```powershell
pwsh -File scripts/package.ps1
pwsh -File scripts/package-verify.ps1
```

Warnings are errors; nullable is enabled; implicit usings are disabled.

## Repository map

| Path | Role |
| --- | --- |
| `src/XGrid.Frontend.Avalonia/` | Avalonia shell. |
| `src/XGrid.Core.Xemu/` | Launch planning, hosting, sinks, save-state wrapper. |
| `src/XGrid.Diagnostics/` | Serilog, bug reports, usage statistics and update checks. |
| `src/XGrid.Input/` | Pad model and mapping. |
| `src/XGrid.Xbe/`, `src/XGrid.XboxFs/` | XBE/FATX/XDVDFS readers. |
| `core/xgrid-core/` | XGrid native additions. |
| `core/xemu-patches/` | Upstream edit record. |
| `tests/` | Unit/integration tests. |
| `docs/` | User documentation and reference. |
| `wiki/` | Wiki-ready pages. |
| `scripts/` | Build, test, format, core, package. |

## References

`References2/` is a **read-only** oracle set. Never delete, move or rewrite
anything inside it. Do not run cleanup commands against it. Extract facts and
port only GPL-compatible code with notices.

D:\repos\CSharp_XGrid\References2\CopettiDocumentation
D:\repos\CSharp_XGrid\References2\Cxbx-Reloaded-master
D:\repos\CSharp_XGrid\References2\envytools-master
D:\repos\CSharp_XGrid\References2\nv2a-trace-master
D:\repos\CSharp_XGrid\References2\rpcs3-0.0.43
D:\repos\CSharp_XGrid\References2\xbased-1.2.3
D:\repos\CSharp_XGrid\References2\XboxDevWiki
D:\repos\CSharp_XGrid\References2\xemu-0.8.139
D:\repos\CSharp_XGrid\References2\xemu-0.8.140
D:\repos\CSharp_XGrid\References2\xemu-modern-gui-2.6
D:\repos\CSharp_XGrid\References2\xemu-Playtest-v2
D:\repos\CSharp_XGrid\References2\XPSemu-Chihiro-chihiro-alpha-2
D:\repos\CSharp_XGrid\References2\xqemu-master

## Games

"E:\Microsoft Xbox"
"E:\Sega Chihiro"
"H:\Tests\XBOXReady"
"H:\Tests\XBOXTest"

## Tools

"C:\msys64"
"C:\ninja"
"C:\Qt"
"C:\cmake"

## Requirements

D:\repos\CSharp_XGrid\data\requirements\chiriro
D:\repos\CSharp_XGrid\data\requirements\xbox
D:\repos\CSharp_XGrid\data\requirements\chiriro\chihiro_xbox_bios.bin
D:\repos\CSharp_XGrid\data\requirements\chiriro\fpr21042_m29w160et.bin
D:\repos\CSharp_XGrid\data\requirements\chiriro\ic10_g24lc64.bin
D:\repos\CSharp_XGrid\data\requirements\chiriro\ic11_24lc024.bin
D:\repos\CSharp_XGrid\data\requirements\chiriro\pc20_g24lc64.bin
D:\repos\CSharp_XGrid\data\requirements\chiriro\ver1305.bin
D:\repos\CSharp_XGrid\data\requirements\xbox\Complex_4627.bin
D:\repos\CSharp_XGrid\data\requirements\xbox\eeprom.bin
D:\repos\CSharp_XGrid\data\requirements\xbox\mcpx_1.0.bin
D:\repos\CSharp_XGrid\data\requirements\xbox\xbox_hdd.qcow2

## Version control

- Run "jb inspectcode" before a push --- Fix all warnings and errors before a push

- **Push everything after every commit.** Run both:

  ```powershell
  git push --all origin
  git push --tags origin
  ```

  A plain `git push` pushes only the current branch and silently leaves a
  feature branch, stash or tag on this machine. That is not "pushed".
- A branch is not saved until it has an upstream and appears on `origin`.
  Create branches with `git push -u origin <branch>`.
- Run `pwsh -File scripts/git-audit.ps1` before reporting work as done. It must
  print `CLEAN`. If it reports stranded work, commit, push, and run it again.
- If a push fails (credentials, network, rejected ref), fix it and push again.
  Never end a session with unpushed commits and never treat a failed push as
  done.
- Stashes are local-only. Commit the work to a branch and push it instead of
  leaving it in `git stash`.

## Documentation

- User documentation starts at `docs/index.md`; the sidebar is
  `docs/_sidebar.md`.
- Keep `wiki/` in sync for user-visible behavior.
- No historical session logs, wave notes or internal task narratives in the user
  documentation.
- Update the docs in the same change as the behavior.

## Licensing

XGrid is GPL-2.0-or-later. The vendored xemu/QEMU tree keeps its per-file
GPL/LGPL/MIT notices. Third-party components and ported modules are recorded in
`THIRD_PARTY_NOTICES.md`. See `docs/legal/licensing.md` and
`docs/legal/porting-policy.md`.
