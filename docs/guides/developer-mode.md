# Developer mode and the QEMU gdbstub

XGrid can start the native core with QEMU's **gdbstub**. It is a development
tool for homebrew XBEs and for inspecting a running title. It is **off by
default** and listens on **loopback only** unless remote access is explicitly
enabled.

## Enable it

Open **Settings → Developer**:

- **Enable the QEMU gdbstub** opens the stub for the next power-on.
- **Port** defaults to `1234` and accepts `1`–`65535`.
- **Start the guest paused and wait for a debugger** passes QEMU's `-S`; the
  guest stays at the reset vector until a debugger continues it.
- **Allow remote debuggers** changes the bind address from `127.0.0.1` to
  `0.0.0.0`. Leave it off unless a debugger on another machine needs it.

Save the settings, then power on. The same options are available to a headless
run:

```powershell
XGrid.exe --headless --gdb --gdb-port 1234 --gdb-wait --seconds 60 `
  --screenshot shot.png --disc "D:\Games\Halo.iso"
```

`--gdb-wait` implies a paused guest. `--gdb-remote` exposes the stub on all
interfaces; `--gdb` alone leaves it on loopback.

The Developer page also shows whether the port is listening and whether a
debugger is attached. The shell reads the host TCP table; it never connects to
the stub itself.

## Connect with gdb

The guest is a 32-bit x86 (Pentium III) target:

```text
gdb
(gdb) set architecture i386
(gdb) target remote 127.0.0.1:1234
(gdb) info registers
(gdb) continue
(gdb) detach
```

At the reset vector the stub reports `eip=0xfff0` and `cs=0xf000`. A breakpoint
at the linear reset address works:

```text
(gdb) break *0xfffffff0
(gdb) continue
(gdb) detach
```

`Ctrl+C` stops the guest; `continue` resumes it. `detach` leaves the guest
running and closes the connection. `quit` disconnects the debugger. Closing the
game or shell ends the core process and the stub with it; if gdb keeps waiting
on the closed remote, press `Ctrl+C` and `quit` to close it.

The gdbstub stops the **guest CPU**, not the shell. The shell's pause/step,
save-state and screenshot controls use the separate control channel; the
Activity page and the core's own window stay responsive while the debugger is
attached. A save state can be requested while gdb has the guest stopped; the
core performs it on its own main loop.

## Symbols

An XBE is not an ELF, so gdb needs a symbol file from the homebrew build (the
linked ELF or COFF, or a symbol file converted to a format gdb can load; gdb
does not read a raw PDB). XBE section headers store
**absolute virtual addresses**, usually the image base plus the section RVA. The
runtime address of a section is therefore the value in its header, not the base
plus that value again:

```text
Runtime address = section.VirtualAddress
```

Open **Settings → Developer → XBE symbols**, choose the XBE and the matching
symbol file, and select **Build gdb script**. XGrid reads the XBE header and
section table, picks the executable section, and generates:

```text
set architecture i386
target remote 127.0.0.1:1234
add-symbol-file "C:/build/app.elf" 0x00011000
# XBE image base 0x00010000, entry point 0x00011000
```

Copy the script into a file and start gdb with `gdb -x symbols.gdb`, or paste the
commands into an existing session. The address after `add-symbol-file` is the
runtime address of the code section, not a file offset. Replace it with the
executable section's address if your build has a different layout.

## Ghidra and IDA

Both tools can drive the same gdb session:

- **Ghidra:** Debugger → Connect → gdb, target `127.0.0.1:1234`, processor
  `x86` (32-bit), then import the homebrew program's symbols.
- **IDA:** Debugger → Attach → Remote GDB, host `127.0.0.1`, port `1234`,
  architecture `x86`.

Use the same `-S`/`continue` flow. `detach` leaves the guest running.

## Vulkan debug capability and quirk overrides

The Vulkan backend has debug-only overrides for testing lower-tier paths and
driver workarounds. They are **off by default**, read once when the device is
created, and never exposed in the shell UI. Set the environment before starting
XGrid so the core child process inherits it:

```powershell
$env:XGRID_VK_DEBUG_CAPS = '-gpl,-swizzle'
$env:XGRID_VK_DEBUG_QUIRKS = '+no_interp'
```

Or launch the core directly with `-config_path` and put the same values in the
configuration:

```toml
[display.vulkan]
debug_caps = '-gpl,-swizzle'
debug_quirks = '+no_interp'
```

A non-empty environment variable overrides the matching TOML key. Tokens are
comma- or space-separated and processed left to right; unknown or malformed
tokens are logged and ignored. `debug_caps` takes `-name` entries (and `-all`
for every capability). `debug_quirks` takes `+name` or a bare `name` to enable,
`-name` to disable, and `all`, `+all` or `-all` for every quirk. Quirks start
from the driver defaults and the override is applied on top.

### Capabilities (`XGRID_VK_DEBUG_CAPS`)

| Name | Disables | Fallback |
| --- | --- | --- |
| `eds1` | `VK_EXT_extended_dynamic_state` | Rasterizer, depth and stencil state is baked into the pipeline key. |
| `vids` | `VK_EXT_vertex_input_dynamic_state` | Vertex bindings and attributes are baked into the pipeline key. |
| `gpl` | `VK_EXT_graphics_pipeline_library` and `VK_KHR_pipeline_library` | Monolithic graphics pipelines. |
| `cbc` | `VK_EXT_custom_border_color` | Nearest standard border color is selected instead. |
| `mem_budget` | `VK_EXT_memory_budget` | VMA allocator without memory-budget queries. |
| `present_id` | `VK_KHR_present_id` | No present IDs, and `present_wait` is also disabled. |
| `present_wait` | `VK_KHR_present_wait` | Present IDs stay enabled; VRR pacing uses the host path. |
| `swizzle` | Image-view component swizzling | The pixel shader applies the texture component swizzle. |
| `vk13` | Vulkan 1.3 shader demotion features | Device target is capped at Vulkan 1.2 and SPIR-V 1.5 (`discard` lowers to `OpKill`). |
| `all` | Every capability above (`-all`) | All fallbacks combined. |

The hybrid interpreter requires `eds1`, `vids` and `gpl`; disabling any of them
leaves the specialized pipeline path in use.

### Quirks (`XGRID_VK_DEBUG_QUIRKS`)

| Name | Default | Effect |
| --- | --- | --- |
| `no_eds1` | On for Intel Windows drivers before 100.9684 | Treat extended dynamic state as unavailable. |
| `no_vids` | On for Intel Windows drivers before 101.7092 and AMD on Windows | Treat dynamic vertex input as unavailable. |
| `no_gpl` | On for AMD proprietary/open-source drivers | Build monolithic pipelines instead of linking pipeline libraries. |
| `no_interp` | Off | Disable the hybrid interpreter pipeline and use specialized pipelines only. |
| `linear_display` | On | Prefer a linear-tiled display image; `-linear_display` prefers optimal tiling where supported (the NVIDIA display workaround is skipped). |

The backend logs the effective configuration in `<data>/xemu/xgrid.log`:

```text
Vulkan: quirks: no_gpl,linear_display (driver defaults: no_gpl,linear_display; overrides: +no_gpl)
Vulkan: extended dynamic state: off; dynamic vertex input: on; pipeline libraries: on
Vulkan: capabilities: vk13=on swizzle=on cbc=on mem_budget=on present_id=on present_wait=on
Vulkan: debug capabilities disabled: gpl
Vulkan: hybrid interpreter disabled (quirk no_interp)
```

## RenderDoc frame capture

The core compiles RenderDoc in-application API support and exposes an
**opt-in** capture at the NV2A guest-frame boundary for both OpenGL and Vulkan.
It is **off by default**: unless one of these environment variables is set when
the core launches, the core does not load `renderdoc.dll` or `librenderdoc.so`,
and normal runs do no capture work.

| Variable | Values | Meaning |
| --- | --- | --- |
| `XGRID_RENDERDOC_FRAMES` | `0` (default) or `1`..`300` | Guest frames to capture. `0` disables the hook. |
| `XGRID_RENDERDOC_DELAY_FRAMES` | `0` (default) or `1`..`1000000` | Guest-frame boundaries to wait after RenderDoc target control connects before starting. |

To use it, inject RenderDoc into the `XGridCore` process (launch the core from
RenderDoc or enable its global process hook). Set the variables in the
environment before starting XGrid so the core child process inherits them, or
launch the core directly with them, and let RenderDoc target control connect.
The request captures once; delayed frames
count only while RenderDoc is connected. XGrid never ends a capture that
RenderDoc started itself, and if RenderDoc ends a requested capture early the
schedule stops. RenderDoc writes its own capture files. The shell never loads
RenderDoc or receives a frame, and no capture files are bundled or uploaded.
An opt-in launch without RenderDoc reports the unavailable library and keeps
running; the native test suite covers parsing and scheduling without RenderDoc
installed. Captures are local debugging artifacts and must not be committed.

## Security

The gdbstub has **no authentication** and can read and write guest memory. It
only accepts loopback connections by default. **Allow remote debuggers** or
`--gdb-remote` exposes it to the local network; only use that on a trusted
network, and disconnect the debugger when you are done. The stub is a
development tool: normal launch paths leave it off, and it does not change the
game compatibility surface.

## Troubleshooting

- **Connection refused:** save the settings and power on again; the stub is
  opened by the core, not the shell.
- **Port already in use:** choose another port.
- **The guest is stopped:** send `continue` in gdb, or detach.
- **No symbols:** confirm the homebrew symbol file matches the XBE build and
  use the section's runtime address, not the file offset.
