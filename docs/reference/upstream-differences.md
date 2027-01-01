# XGrid core vs the xemu 0.8.139 baseline

This page documents the historical starting delta between the XGrid core in
`core/` and the pristine **xemu 0.8.139** baseline in
`References2/xemu-0.8.139`. XGrid's core now evolves separately from xemu, so
this is a baseline record rather than a commitment to track upstream releases.
It is a developer and advanced-user reference; the user-facing behavior is
described in the guides.

> `References2/` is a read-only oracle. Compare against it, but never edit,
> move or clean it. The product source is the tracked `core/` tree.

## Baseline and provenance

| Item | Value |
| --- | --- |
| Upstream baseline | xemu 0.8.139 in `References2/xemu-0.8.139` |
| XGrid core | xemu 0.8.139 lineage + XGrid changes in `core/`, now evolving separately |
| Recorded upstream commit | `aa54c34cae1c09410d74c69a44210a9867fe2d16` (`core/XEMU_COMMIT`) |
| Reviewed upstream commit | `9896f073e739a46102d8f4b97c7eaa3bac54c1aa` (`core/XEMU_REVIEWED_COMMIT`) |
| XGrid-native code | `core/xgrid-core/` |
| Upstream edit record | `core/xemu-patches/` (retained patches through `0272`) |
| Ported arcade machine | `core/hw/xbox/chihiro/` |
| Third-party notices | `THIRD_PARTY_NOTICES.md`, `docs/legal/licensing.md` |

The comparison below ignores build outputs (`build/`, `dist/`), downloaded Meson
subprojects, documentation and line-ending-only differences. It is a source
comparison, not a claim that every changed line is listed.

### By the numbers

| Measure | Count |
| --- | --- |
| Existing upstream source/build files changed | 166 |
| Patch files in the current record | 260 |
| New Sega Chihiro files | 34 |
| Files under `core/xgrid-core/` (including vendored libraries and presets) | 299 |

`ui/xemu-input.c` alone accounts for 2,720 added lines because it carries the
Chihiro JVS, gun, card and force-feedback input paths as well as the shell pad
hooks.

## At a glance

| Capability | Upstream xemu 0.8.139 | XGrid core |
| --- | --- | --- |
| **Process model** | Standalone `XGridCore.exe` / `xemu` | Standalone `XGridCore.exe` / `xemu`; the shell launches one process per session |
| **Shell integration** | None | Separate game-window focus, four-pad input sink with rumble return, core-side filter/overlay, screenshots, H.264 MP4 recording with PCM audio (MJPEG AVI fallback), playback, snapshots and disc requests; a loopback control channel gives the separate process the same playback/snapshot/disc/memory-unit operations |
| **Tooling** | None | RAM-only guest memory read/write/hash for trainers, achievements, save editors and TAS tools; core-side `.xgin` input recording and replay over a save state |
| **Media** | ISO/XISO and raw block images | ISO/XISO, CHD, CCI, ZArchive and extracted game folder drivers with XGD offset detection |
| **Renderers** | OpenGL, Vulkan, NULL | OpenGL, Vulkan, NULL; Vulkan keeps disk-backed SPIR-V and pipeline caches |
| **Picture controls** | DAC palette and gamma only | Final-blit brightness, contrast, saturation and gamma, FXAA, downsampling, integer scaling, signed overscan, per-edge cropping, host anisotropic filtering and optional Vulkan librashader shader presets selected by the shell |
| **Input** | SDL keyboard/gamepad | SDL **plus** the shell's four-port shared section; per-port XID controller types (Xbox Controller, Controller S, steering wheel, light gun, Steel Battalion controller) with light-gun/SBC pointer aim and the SBC report; Chihiro JVS and light guns |
| **Fast-forward** | Standalone emulation speed only | 1–8× vblank pace, guest virtual-clock scale and virtual-rate APU pacing with host audio muted while scaled and a core-drawn speed badge; Space cycles 4× → 8× → 1×, or the shell selects 1–8× over the control channel |
| **Save states** | Core snapshot UI | Core snapshots exposed as four slots and a session state over the control channel |
| **Memory cards** | No host-facing memory-unit API | XMU attach/detach/list through the control channel, restored from `[input.peripherals.*]`; the shell creates, browses, imports, exports, organizes and deletes 8 MB FATX card entries |
| **Machines** | Xbox | Xbox **plus** Sega Chihiro media board, DIMM, JVS, cards and netboard |
| **EEPROM profile** | Fixed North America / NTSC-M generation | Region, language, video standard, video/audio flags and DVD region applied to an existing EEPROM, preserving its keys and identity; the shell resolves the region from the disc's XBE certificate and supports per-title video flags |
| **Audio** | QEMU audio backends | Backends **plus** DirectSound device GUIDs and the `-audio-drivers` probe |
| **Xbox Live Communicator** | USB XBLC device source exists but is not attached | Configuration-selected expansion-slot peripheral type `2`, lazy host microphone/earpiece streams, `[audio.xblc]` enable/gain settings, 1 ms frame sample pacing with silence fill and bounded queues |
| **Build** | Upstream Meson options | `xgrid_vulkan`, the `xgrid-core` subdir and Windows ARM64 build fixes |

## Current patch record

A later patch, `0057-ui-remove-imgui.patch`, removes the `ui/xui/` subtree and
the ImGui/ImPlot dependency entirely: the core has no user interface, the
presentation filter and screenshot helpers moved to `ui/xemu-present.cc`, and
the DXGI presenter moved to `ui/win32-dxgi-present.cc`. The rows below record
the upstream changes at the time they landed; where they name a `ui/xui/` file,
read the current location from the map at the end of this page.

| Patch | Area | Existing upstream files touched |
| --- | --- | --- |
| `0007-ui-in-process-core.patch` | Historical in-process host, thread stack, `sigsetjmp` shim, library mode, `xgrid_core.dll`; the shims were reverted by `0116` | `include/qemu/thread.h`, `include/system/os-win32.h`, `meson.build`, `ui/xemu.c`, `util/oslib-win32.c`, `util/qemu-thread-win32.c` |
| `0008-ui-shell-pads.patch` | Bind a controller to every port the keyboard did not take and return XID rumble to the shell pads | `ui/xemu-input.c`, `ui/xemu-input.h` |
| `0009-ui-fast-forward.patch` | Vblank pace multiplier | `ui/xemu.c`, `ui/xemu-run.h` |
| `0010-ui-presentation-filter-overlay.patch` | Core-side presentation filter and FPS overlay | `ui/xui/gl-helpers.cc`, `ui/xui/main.cc` |
| `0011-ui-dxgi-exit-cleanup.patch` | Do not call GL after the context is gone | `ui/xui/win32-dxgi-present.cc` |
| `0012-ui-fast-forward-clock.patch` | Scale the guest virtual clock with fast-forward | `include/system/cpu-timers.h`, `system/cpus.c`, `ui/xemu.c` |
| `0013-d3d11-renderer.patch` | Direct3D 11 renderer and shader cache (superseded by `0058-d3d11-removal.patch`) | `config_spec.yml`, `hw/xbox/nv2a/nv2a.c`, `hw/xbox/nv2a/pgraph/*`, `meson.build`, `meson_options.txt` |
| `0014-ui-in-process-screenshot.patch` | Core-side screenshot request | `ui/xemu-snapshots.h`, `ui/xui/main.cc` |
| `0015-ui-dxgi-interop-presentation.patch` | WGL/DXGI interop keeps native flip presentation on NVIDIA | `ui/xui/win32-dxgi-present.cc` |
| `0016-core-disc-formats.patch` | Select the XGrid disc driver from the file extension | `system/vl.c` |
| `0017-core-audio-device.patch` | DirectSound device GUID and audio-driver probe | `qapi/audio.json`, `audio/dsoundaudio.c`, `ui/xemu.c` |
| `0018-core-chihiro.patch` | Sega Chihiro machine, boards, JVS, cards, guns, force feedback and netboard | `block/meson.build`, `config_spec.yml`, `hw/ide/core.c`, `hw/usb/hcd-ohci.c`, `hw/xbox/*`, `system/vl.c`, `ui/*`, `ui/xui/*` |
| `0019-block-snapshot-skip-nonsnapshot.patch` | Let the all-device snapshot path skip devices that cannot snapshot (Chihiro DIMM) | `block/snapshot.c` |
| `0020-ui-frame-pacing-and-clear.patch` | Core presentation frame limit/skip, safe fast-forward clock update, Space handling, full-target clear/edge clamp and black out-of-range rows for an embedded picture shorter than its video mode | `hw/xbox/nv2a/pgraph/gl/display.c`, `system/cpus.c`, `ui/xemu.c`, `ui/xui/gl-helpers.cc`, `ui/xui/win32-dxgi-present.cc` |
| `0021-build-meson-introspect.patch` | Read Meson build options from the configured build directory so a Rust-less host can regenerate them | `Makefile` |
| `0022-repo-ignore-xemu-patches.patch` | Keep the patch record tracked and ignore generated Meson wrap-hash files | `.gitignore` |
| `0023-core-dsp56300-hash.patch` | Verify the dsp56300 release archive SHA-256 before unpacking | `subprojects/dsp56300/meson.build` |
| `0024-core-xbox-snapshot-store.patch` | Use a dedicated qcow2 store when the Xbox HDD cannot hold snapshots; read snapshot metadata from the selected store; make the HDD format explicit | `config_spec.yml`, `hw/xbox/xbox.c`, `hw/xbox/xbox.h`, `hw/xbox/chihiro/chihiro.c`, `hw/xbox/chihiro/chihiro.h`, `system/vl.c`, `ui/xemu-snapshots.c` |
| `0025-core-chihiro-gamepad-map.patch` | Choose each player's cabinet gamepad, tune the steering and player-2 aim dead zones and trigger threshold, and remap cabinet buttons and triggers | `config_spec.yml`, `ui/xemu-input.c` |
| `0026-ui-gpu-filter-expansion.patch` | Add sharp-bilinear, curved-CRT, bicubic and Lanczos GPU presentation filters; replace the hard CRT mask with a beam/aperture-grille profile | `xgrid-core/display/xgrid-display.c`, `xgrid-core/display/xgrid-display.h`, `ui/xui/gl-helpers.cc` |
| `0027-ui-more-gpu-filters.patch` | Add Scale2x, slot-mask and shadow-mask CRT profiles, CAS sharpening, and the two-pass FSR 1.0 EASU/RCAS scaler | `xgrid-core/display/xgrid-display.c`, `xgrid-core/display/xgrid-display.h`, `ui/xui/gl-helpers.cc` |
| `0028-build-winarm64.patch` | Move the MinGW system libraries to the link line and add the AArch64 context save/restore path | `build.sh`, `util/oslib-win32.c` |
| `0029-winarm64-setjmp.patch` | Use the MinGW-w64 CRT `setjmp`/`longjmp` pair on AArch64 | `include/system/os-win32.h`, `util/oslib-win32.c` |
| `0030-winarm64-disable-compat-reporter.patch` | Omit the compatibility reporter from the Windows ARM64 build | `ui/xui/compat.cc`, `ui/xui/compat.hh`, `ui/xui/main.cc`, `ui/xui/menubar.cc` |
| `0031-ui-recording-hook.patch` | Sample the core's composed picture for H.264 MP4 / MJPEG AVI recording | `ui/xui/gl-helpers.cc`, `ui/xui/gl-helpers.hh`, `ui/xui/main.cc` |
| `0032-core-eeprom-profile.patch` | Apply a configurable EEPROM region/language/video-standard profile without changing the file's keys | `config_spec.yml`, `hw/xbox/eeprom_generation.c`, `hw/xbox/eeprom_generation.h`, `system/vl.c` |
| `0033-ui-fast-forward-hooks.patch` | Keep the shell's fast-forward message working through the Chihiro raw-input hook and apply the pace on the core loop | `ui/xemu.c`, `ui/xemu-run.h`, `ui/xemu-input.c` |
| `0034-ui-shell-rumble.patch` | Return XID rumble from shell-bound pads through the input sink and stop it when a pad is unbound | `ui/xemu-input.c` |
| `0035-vk-disk-cache.patch` | Persist the Vulkan pipeline cache and generated SPIR-V modules in a verified on-disk cache | `hw/xbox/nv2a/pgraph/vk/*` |
| `0036-core-colour-geometry.patch` | Add final-blit colour adjustments, integer scaling and overscan cropping | `config_spec.yml`, `ui/xui/gl-helpers.cc` |
| `0037-d3d11-anisotropy.patch` | Anisotropic filtering in the Direct3D 11 sampler cache (superseded by `0058-d3d11-removal.patch`) | `hw/xbox/nv2a/pgraph/d3d11/texture.c` |
| `0038-ui-control-channel.patch` | Start the separate-process control channel beside the machine and stop it on shutdown | `ui/xemu.c` |
| `0039-core-256mb-mem.patch` | Allow and map the experimental 256 MB `sys.mem_limit` value | `config_spec.yml`, `system/vl.c` |
| `0040-ui-xmu-manager.patch` | Report memory-unit bind/unbind to the manager and restore cards on shell-bound pads | `ui/xemu-input.c` |
| `0041-core-recording-audio.patch` | Feed the APU's mixed frame buffer to the video recorder | `hw/xbox/mcpx/apu/monitor.c` |
| `0042-core-version-sh.patch` | Use a POSIX shell and test for the version header so Windows CI does not resolve the WSL bash stub | `scripts/xemu-version.sh` |
| `0043-core-wasapi.patch` | Add a WASAPI audio backend, its QAPI options and its default priority | `meson.build`, `meson_options.txt`, `qapi/audio.json`, `audio/meson.build`, `audio/audio.c`, `audio/audio_template.h` |
| `0044-core-snapshot-reload.patch` | Capture the XBE title before the save holds the pgraph lock and refresh GL surfaces/textures after a snapshot load | `ui/xemu-snapshots.c`, `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c` |
| `0045-core-apu-lock-yield.patch` | Yield the APU lock between DSP frames so a slow audio thread does not starve the guest or block a snapshot quiesce | `hw/xbox/mcpx/apu/apu.c` |
| `0046-core-apu-monitor-mute.patch` | Mute the APU monitor SDL stream for the null and WAV sinks and expose the selected QEMU driver name | `audio/audio.c`, `include/qemu/audio.h`, `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/monitor.c` |
| `0047-core-apu-monitor-qemu-audio.patch` | Feed the APU monitor mix to the selected QEMU backend through a ring and callback, keeping SDL as a muted pacing fallback | `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/monitor.c` |
| `0048-core-xgridcore-branding.patch` | Rename the standalone core window, SDL metadata, NVIDIA profile and log to XGridCore | `ui/xemu.c` |
| `0049-gl-atomic-cache-writes.patch` | Write the OpenGL shader binary and LRU list through GLib's atomic file replacement | `hw/xbox/nv2a/pgraph/gl/shaders.c` |
| `0050-per-title-cache-dirs.patch` | Put OpenGL and Vulkan caches under the shell-selected per-title `shader_cache_dir` | `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/vk/cache.c` |
| `0051-point-size-begin-end.patch` | Ignore `SET_POINT_SIZE` inside a `BEGIN/END` block and add the point-size unit test | `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `tests/xbox/point_size/` |
| `0052-vertex-inline-ub-d3d.patch` | Convert inline UB_D3D attributes from BGRA to RGBA and add the vertex-inline unit test | `hw/xbox/nv2a/pgraph/vertex.c`, `tests/xbox/vertex_inline/` |
| `0053-gl-unpack-alignment.patch` | Read GL texture uploads at byte alignment so narrow 1 BPP textures are not corrupted | `hw/xbox/nv2a/pgraph/gl/texture.c` |
| `0054-glsl-point-size-scale.patch` | Apply the resolution scale once at `gl_PointSize` so programmable sprites keep their size | `hw/xbox/nv2a/pgraph/glsl/vsh.c`, `hw/xbox/nv2a/pgraph/glsl/vsh-ff.c`, `tests/xbox/glsl_point_size/` |
| `0055-glsl-point-sprite-orientation.patch` | Flip the point-sprite texture coordinate vertically and add the orientation test | `hw/xbox/nv2a/pgraph/glsl/psh.c`, `hw/xbox/nv2a/pgraph/glsl/psh.h`, `tests/xbox/glsl_point_sprite/` |
| `0084-vulkan-validation-handoff.patch` | Enable the SPIR-V 1.6 demote-to-helper-invocation feature and hand the display image back to the renderer through a semaphore ring | `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/display.c`, `ui/xemu-vk-present.cc`, `ui/xemu-vk-present.h`, `ui/xemu-vk-present-stub.c` |
| `0085-window-fullscreen.patch` | Add the `WINDOW_FULLSCREEN` command and let the core's own window handle F11 | `ui/xemu.c`, `ui/xemu-window.h`, `xgrid-core/abi/xgrid-core.c`, `xgrid-core/abi/xgrid-core-internal.h`, `xgrid-core/command/xgrid-commands.c`, `xgrid-core/control/xgrid-control.c`, `xgrid-core/protocol/xgrid-protocol.h` |
| `0088-vulkan-platform-surfaces.patch` | Build Vulkan on Linux and macOS and create X11, Wayland and MoltenVK Metal surfaces; serialize the presenter and renderer queue calls on single-queue devices, add the missing transfer-source usage, drop the unused external-memory requirements and the removed ImGui/ImPlot license entries | `meson.build`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/buffer.c`, `hw/xbox/nv2a/pgraph/vk/command.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/gpuprops.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `ui/xemu-vk-present.cc`, `ui/xemu-vk-present.h`, `ui/xemu-vk-present-stub.c`, `scripts/gen-license.py` |
| `0089-vulkan-present-handoff.patch` | Leave the PRESENTING submit in flight, queue the display pass behind it, and reap the fence and framebuffers on the next command-buffer use instead of draining at present | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0090-macos-moltenvk-portability.patch` | Make the Vulkan path tolerate MoltenVK's portability subset: enable the portability device extension, stop enabling legacy device layers, make geometry and fill-mode features optional, skip geometry stages when unavailable, and enable Metal's mandatory primitive restart | `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/gpuprops.c`, `hw/xbox/nv2a/pgraph/vk/shaders.c` |
| `0091-host-audio-streams.patch` | Move the APU monitor pacing clock and the Xbox Live Communicator headset onto the host audio stream interface, and use GLib for the default voice-worker count, so `hw/` no longer includes SDL for audio | `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/monitor.c`, `hw/xbox/mcpx/apu/apu.c`, `hw/xbox/mcpx/apu/vp/vp.c`, `hw/xbox/xblc.c` |
| `0092-host-audio-backend.patch` | Open the APU monitor's output voice through the host audio device interface, remove QEMU audio types from the APU header, store the default QEMU audio backend in the core context, and cover the context round-trip | `audio/audio.c`, `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/monitor.c`, `tests/unit/test-xgrid-context.c` |
| `0093-host-window-contract.patch` | Add the host window contract and route the Vulkan and DXGI presenters through its native handle, video-driver, pixel-size and visibility queries; move the Metal view ownership to the SDL host window | `ui/xemu.c`, `ui/xemu-vk-present.cc`, `ui/win32-dxgi-present.cc`, `ui/win32-dxgi-present.h` |
| `0094-host-input-contract.patch` | Add one host pad record/source dispatch, move the XGD-versus-SDL choice out of controller and rumble code, and add the source-dispatch unit test | `ui/xemu-input.c`, `tests/unit/test-xgrid-host-input.c`, `tests/unit/meson.build` |
| `0095-remove-legacy-embedder.patch` | Remove the SDL include from the process entry point and the hidden/reparent window path from the core's SDL window; the core always opens a normal top-level game window and the shell only locates/focuses it | `system/main.c`, `ui/xemu.c`, `tests/unit/test-xgrid-settings.c` |
| `0096-host-gl-loader.patch` | Move the SDL offscreen GL context to `ui/xemu-gl-context.c`, route the macOS debug entry-point lookup through `xgrid-core/gl/xgrid-host-gl.h`, and leave `hw/` with only the portable `gloffscreen.h` contract | `hw/xbox/nv2a/pgraph/gl/debug.c`, `hw/xbox/nv2a/pgraph/gl/meson.build`, `hw/xbox/nv2a/pgraph/thirdparty/gloffscreen/sdl.c`, `hw/xbox/nv2a/pgraph/thirdparty/gloffscreen/gloffscreen.h`, `hw/xbox/nv2a/pgraph/thirdparty/meson.build`, `ui/meson.build` |
| `0097-core-extended-stats.patch` | Add the `mspf_us`, `frame_us` and `last_stall_time` fields used by the extended statistics snapshot | `hw/xbox/nv2a/debug.h`, `hw/xbox/nv2a/pgraph/profile.c` |
| `0098-app-branding.patch` | Use the XGrid icon and version resource for the core | `version.rc`, `data/xemu_64x64.png` |
| `0099-nv2a-build-warnings.patch` | Initialize the blit, image and vertex state that the compiler cannot prove is assigned, and stop the default branches from falling through | `hw/xbox/nv2a/pgraph/gl/blit.c`, `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/blit.c`, `hw/xbox/nv2a/pgraph/vk/image.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `hw/xbox/nv2a/pgraph/vk/vertex.c` |
| `0100-build-remove-imgui.patch` | Drop the removed ImGui/ImPlot subprojects from the source archive | `scripts/archive-source.sh` |
| `0101-nv2a-upstream-fixes.patch` | Set `DIRTY_MEMORY_NV2A` on blit and surface downloads, fix the R6G5B5 conversion, download dirty surfaces before vertex fetch and remove the point-sprite linear-texture assert | `hw/xbox/nv2a/pgraph/gl/blit.c`, `gl/surface.c`, `gl/constants.h`, `gl/vertex.c`, `glsl/psh.c`, `pgraph/texture.c`, `vk/blit.c`, `vk/surface.c`, `vk/constants.h`, `vk/texture.c` |
| `0102-ui-remove-snapshot-thumbnails.patch` | Remove the GL-only save-state thumbnail path; new snapshots write an empty thumbnail field and old ones are skipped without a GL context | `ui/xemu-thumbnail.cc`, `ui/xemu-snapshots.c`, `ui/xemu-snapshots.h`, `ui/xemu.c`, `ui/meson.build` |
| `0103-core-recording-frame-sink.patch` | Sample the frame sink after present for recording, and keep the recording read independent of the backend | `ui/xemu.c` |
| `0104-nv2a-two-sided-lighting.patch` | Two-sided fixed-function lighting with back material/ambient/diffuse/specular sources and the back-light methods, plus `rgba` swizzles in the generated vertex and pixel shaders | `hw/xbox/nv2a/nv2a_regs.h`, `hw/xbox/nv2a/pgraph/glsl/psh.c`, `psh.h`, `vsh.c`, `vsh.h`, `vsh-ff.c`, `pgraph/methods.h.inc`, `pgraph/pgraph.c`, `pgraph/pgraph.h` |
| `0105-nv2a-shader-cache-bounds.patch` | Reject corrupt or legacy shader-cache files by bounding the metadata and program lengths against the file size and fixed limits, then delete the entry | `hw/xbox/nv2a/pgraph/gl/shaders.c` |
| `0106-nv2a-rcp-rounding.patch` | Round generated vertex-shader RCP/RCC results towards zero to match hardware and avoid geometry drift | `hw/xbox/nv2a/pgraph/glsl/vsh-prog.c` |
| `0107-test-ptimer-windows-stack.patch` | Give the PTIMER test a 16 MiB stack on Windows so its 4.4 MB `NV2AState` fixture does not overflow the default stack | `tests/xbox/ptimer/meson.build` |
| `0108-dependency-bumps.patch` | Sync the SDL3, toml++ and VMA wrap pins and move the dsp56300 release/license URLs to the xemu-project organization | `subprojects/sdl3.wrap`, `subprojects/tomlplusplus.wrap`, `subprojects/VulkanMemoryAllocator.wrap`, `licenses/dsp56300.license.txt`, `scripts/archive-source.sh`, `scripts/gen-license.py` |
| `0109-nv2a-vk-fan-topology.patch` | Convert fan and filled-polygon draws to indexed triangle lists in the Vulkan backend, including the GPU winding probe | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/gpuprops.c` |
| `0110-nv2a-renderer-switch-reclaim.patch` | Claim the framebuffer before a renderer switch, park the CPU only once the surface and mailbox are released, and drop the old backend's published frame | `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/pgraph.h` |
| `0111-vulkan-texture-swizzle.patch` | Query the portability subset's image-view format swizzle and apply the Xbox texture component mapping in the generated pixel shader when the image view cannot; keep the depth-texture format markers on the shader path | `hw/xbox/nv2a/pgraph/glsl/psh.c`, `hw/xbox/nv2a/pgraph/glsl/psh.h`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `tests/unit/test-xgrid-shaders.c`, `tests/unit/meson.build` |
| `0112-core-display-counter-sink.patch` | Route a counters-only display sink around the GPU readback and pixel copy, and apply the sink mode from the runtime settings | `ui/xemu.c` |
| `0113-core-capture-staging-buffer.patch` | Reuse one host-visible Vulkan staging buffer for screenshots, recording and headless readbacks instead of allocating a buffer and device memory per capture | `ui/xemu-vk-present.cc` |
| `0114-core-capture-timings.patch` | Measure the last capture path's total, readback and encode time and expose it through the extended statistics snapshot | `ui/xemu.c` |
| `0115-build-remove-inprocess-dll.patch` | Remove the `xgrid_core` shared-library target now that the shell always hosts the core in a separate process | `meson.build` |
| `0116-core-remove-inprocess-shims.patch` | Remove the library-mode run parameter and the dormant configurable thread stack and `sigsetjmp` shims; the standalone core has no native host ABI | `include/qemu/thread.h`, `include/system/os-win32.h`, `ui/xemu.c`, `util/oslib-win32.c`, `util/qemu-thread-win32.c` |
| `0117-native-sanitize-warnings.patch` | Size the Chihiro `/dev/input` path buffer for a full dirent name so the ASan/UBSan build is warning-free | `ui/xemu-input.c` |
| `0118-nv2a-compile-timings.patch` | Measure the last GL shader/program compile and Vulkan pipeline creation, expose them through `STATS`, and warn above a 16 ms budget | `hw/xbox/nv2a/debug.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/profile.c`, `hw/xbox/nv2a/pgraph/vk/draw.c` |
| `0119-record-encode-queue.patch` | Add the shared encode queue to the recording container test targets | `tests/unit/meson.build` |
| `0120-wasapi-low-latency.patch` | Add the WASAPI shared-mode `latency` option and the `IAudioClient3` low-latency path with its 50 ms fallback | `qapi/audio.json`, `audio/wasapiaudio.c` |
| `0121-capture-ring.patch` | Reuse a three-slot Vulkan readback ring and a GL capture framebuffer with a PBO ring for screenshots, recording and headless captures | `ui/xemu-present.cc`, `ui/xemu-vk-present.cc` |
| `0122-wasapi-event-refill.patch` | Gate WASAPI refills on the low-latency engine event while the buffer is more than half full, with the APU timer as a safety net | `audio/wasapiaudio.c` |
| `0123-present-mode.patch` | Add the Vulkan `present.mode` choice (VSync, mailbox, immediate, VRR) with per-surface fallback | `ui/xemu-vk-present.cc` |
| `0124-hdr10.patch` | Enable the swapchain-colorspace extension and add HDR10 ST 2084 surface selection with BT.2020 PQ output and paper/peak nits | `hw/xbox/nv2a/pgraph/vk/instance.c`, `ui/xemu-vk-present.cc` |
| `0125-hdr-scrgb.patch` | Add the scRGB 16-bit linear HDR format with fallback to HDR10 | `ui/xemu-vk-present.cc` |
| `0126-refresh-rate-stats.patch` | Cache the SDL current display refresh rate and expose it to the core statistics snapshot | `ui/xemu.c`, `ui/xemu-window.h` |
| `0127-overlay-refresh-rate.patch` | Show the monitor refresh rate in the core diagnostics overlay | `ui/xemu-overlay.cc` |
| `0128-vulkan-present-validation.patch` | Skip zero-extent swapchain creation and move the overlay placeholder image to the sampled layout before the first draw | `ui/xemu-vk-present.cc` |
| `0129-presenter-modes-stats.patch` | Expose the resolved Vulkan presentation and HDR modes to the statistics snapshot | `ui/xemu-vk-present.cc`, `ui/xemu-vk-present.h`, `ui/xemu-vk-present-stub.c` |
| `0130-vrr-present-wait.patch` | Enable `VK_KHR_present_id`/`present_wait` in VRR and keep two frames in flight | `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `ui/xemu-vk-present.cc` |
| `0131-overlay-presentation.patch` | Show the active presentation and HDR modes in the diagnostics overlay | `ui/xemu-overlay.cc` |
| `0132-letterbox-scissor.patch` | Clip the Vulkan final blit to the picture rectangle so letterbox bars stay black, and keep the core overlay inside the picture | `ui/xemu-vk-present.cc` |
| `0133-compact-diagnostics.patch` | Compact the core diagnostics overlay to eight short lines | `ui/xemu-overlay.cc` |
| `0134-vk-fan-topology-state.patch` | Read the current PGRAPH primitive and polygon mode when choosing the Vulkan fan topology, so a fan drawn after another primitive is still expanded | `hw/xbox/nv2a/pgraph/vk/draw.c` |
| `0135-gl-snapshot-memory.patch` | Invalidate the OpenGL vertex-buffer range and stale surface cache on snapshot load instead of re-uploading the whole VRAM image, bounding the stateful soak | `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/gl/vertex.c` |
| `0136-overlay-placement.patch` | Keep the core overlay inside the picture when aspect-fit adds pillarboxes | `ui/xemu-present.cc` |
| `0137-hdr-soft-tone-map.patch` | Add a clip/soft HDR tone-map setting and a soft-knee highlight roll-off that leaves SDR white unchanged | `ui/xemu-vk-present.cc` |
| `0138-media-service-mode.patch` | Add the machine-less -media-service mode so the shell can probe and browse media without creating a guest | `ui/xemu.c` |
| `0139-gl-uniform-cache.patch` | Skip unchanged OpenGL uniform uploads with a per-binding value cache | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c` |
| `0140-deferred-zpass-reports.patch` | Retire OpenGL ZPASS reports only when the query result is available, poll the FIFO while one is pending, drain before a snapshot save and discard stale reports on load | `pfifo.c`, `pgraph/pgraph.c`, `pgraph/pgraph.h`, `pgraph/gl/renderer.c`, `pgraph/gl/renderer.h`, `pgraph/gl/reports.c`, `pgraph/gl/surface.c`, `pgraph/null/renderer.c`, `pgraph/vk/renderer.h`, `pgraph/vk/reports.c` |
| `0141-texture-stage-pruning.patch` | Bind only texture stages whose shader mode samples a texture | `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/texture.c` |
| `0142-zpass-report-write.patch` | Publish the ZPASS report block with one 16-byte store and set its done flag | `hw/xbox/nv2a/pgraph/pgraph.c` |
| `0143-gl-draw-state-mask.patch` | Apply only the fixed-function register groups that changed since the last draw, with explicit invalidation from clears and surface copies | `hw/xbox/nv2a/pgraph/gl/draw.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/pgraph.h` |
| `0144-surface-to-texture-regions.patch` | Render compatible surface regions directly into the texture, widen safe same-family format pairs and let Vulkan copy the covered sub-rectangle | `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/vk/texture.c` |
| `0145-vk-resolved-present-mode.patch` | Report the Vulkan presentation mode actually selected after fallback in `STATS`, not the requested mode | `ui/xemu-vk-present.cc` |
| `0148-ui-fsr-fallback.patch` | Fall back to the nearest single-pass present when the FSR intermediate target cannot be created, wait for the device before resizing a Vulkan FSR target, and release partially created targets | `ui/xemu-present.cc`, `ui/xemu-vk-present.cc` |
| `0149-ui-localtime.patch` | Use thread-safe `localtime` variants for screenshot timestamps and the Chihiro AN2131 RTC | `ui/xemu-present.cc`, `hw/xbox/chihiro/chihiro-an2131.c` |
| `0150-chihiro-access.patch` | Remove the redundant filesystem `access()` check; the following `open()` still validates the image | `hw/xbox/chihiro.c` |
| `0151-nv2a-swizzle-tests.patch` | Port the xemu 0.8.140 swizzle test hardening: known-answer layout, NDEBUG-proof checks, complement-filled output buffers and `--no-bench` test wiring | `tests/xbox/swizzle/swizzle-test.c`, `tests/xbox/swizzle/meson.build` |
| `0152-macos-libs-gzip.patch` | Accept a gzip-encoded macOS package index from the library mirror before parsing it | `scripts/download-macos-libs.py` |
| `0153-sdl3-3.4.22.patch` | Move the SDL3 fallback wrap from 3.4.20 to the 3.4.22 release tag | `subprojects/sdl3.wrap` |
| `0154-vk-device-lost.patch` | Turn `VK_ERROR_DEVICE_LOST` into a renderer event and clean exit instead of a Vulkan assertion, so the shell can restart with OpenGL | `hw/xbox/nv2a/pgraph/vk/debug.h` |
| `0155-core-diagnostics.patch` | Record the active renderer and graphics device and emit a renderer event when no backend can start, feeding the core diagnostics snapshot | `ui/xemu.c`, `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/vk/instance.c` |
| `0156-nv2a-texture-vram-bounds.patch` | Skip textures whose descriptor runs past top of VRAM instead of asserting, in both the OpenGL and Vulkan renderers; the hardware silently returns data beyond ToM, but the emulator must not read outside its allocation | `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/texture.c` |
| `0157-dsp-bitfield-and-branch.patch` | Implement `EXTRACT`/`EXTRACTU`/`INSERT`, `CLB` and `BSCC` in the DSP interpreter and treat unmapped X/Y accesses as unmapped instead of asserting, so retail DSP code that uses these instructions no longer aborts | `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` |
| `0158-dsp56300-1.0.0.patch` | Move the downloaded dsp56300 release to 1.0.0, pin every target archive SHA-256 and refresh the bundled third-party license text | `subprojects/dsp56300/meson.build`, `licenses/dsp56300.license.txt` |
| `0159-ui-dxgi-no-adapter.patch` | Treat a failed DXGI adapter/output enumeration as no presentation instead of dereferencing a null adapter, so a headless run on a host without an enumerated output keeps rendering through the frame sink | `ui/win32-dxgi-present.cc` |
| `0160-dsp-move-y-long.patch` | Implement the long Y-indexed `move Y:(Rn + xxxx) <-> R` in the DSP interpreter and disassembler; the opcode table declared the instruction but left the emulator null, so retail DSP code that used it aborted on an illegal instruction | `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_dis.c.inc`, `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` |
| `0161-dsp-x-read-log.patch` | Rate-limit the DSP X-memory out-of-range diagnostic; Pro Fishing reads a large external range and the per-read print flooded hundreds of megabytes into the scan log, starving the screenshot window | `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c` |
| `0162-native-security-hardening.patch` | Check the keymap line bound before reading it, subtract RAM pointers as bytes and create memory dumps, WAV captures and qtest logs owner-only | `ui/keymaps.c`, `include/system/ram_addr.h`, `system/qtest.c`, `system/cpus.c`, `audio/wavcapture.c`, `audio/wavaudio.c` |
| `0163-overlay-graphs-and-style.patch` | Add frame-time/frame-rate graph history, host CPU/thread line, corner/margin/scale/opacity/detail/update-interval style and the graph unit test | `ui/xemu-overlay.cc`, `tests/unit/meson.build` |
| `0164-native-bounds-and-dsp-fixes.patch` | Validate border/3D/cubemap texture lengths before upload, revalidate Vulkan dummy bindings after a DMA change, route DSP Y-space peripheral writes, use the reference long-move/branch/CLB cycle totals, and size the JVS frame buffers for maximum-length frames | `hw/xbox/nv2a/pgraph/texture.c`, `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/chihiro/chihiro-an2131.c`, `hw/xbox/chihiro/chihiro-an2131.h`, `hw/xbox/chihiro/chihiro-usb.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc`, `ui/xemu-overlay.cc`, `ui/xemu-overlay.h`, `ui/xemu-present.cc`, `ui/xemu-vk-present.cc` |
| `0165-present-cmath-include.patch` | Include `<cmath>` before using `std::lround` in the GL presentation helper, so the Windows ARM64 CLANGARM64 libc++ build sees the floating-point overloads | `ui/xemu-present.cc` |
| `0166-arm64-native-warnings.patch` | Mark the internal presentation helpers static and keep the FPS metric used in release builds, clearing the Windows ARM64 Clang first-party warnings | `ui/xemu.c`, `ui/xemu-present.cc` |
| `0167-swizzle-test-clock.patch` | Use C `clock()` for the swizzle benchmark timing so the Windows ARM64 test binary links without the mingw-w64 `clock_gettime64` helper | `tests/xbox/swizzle/swizzle-test.c` |
| `0168-vulkan-swapchain-idle.patch` | Force an idle-device swapchain recreation on display out-of-date/surface reset instead of destroying render targets while presentation work may still own them | `ui/xemu-vk-present.cc` |
| `0170-recording-capture-ring.patch` | Move recording onto asynchronous capture leases from the persistent GL/Vulkan rings so the render thread does not allocate or wait per sample; the encode worker waits for the slot and releases it | `ui/xemu.c`, `ui/xemu-present.cc`, `ui/xemu-present.hh`, `ui/xemu-vk-present.cc`, `ui/xemu-vk-present.h`, `ui/xemu-vk-present-stub.c` |
| `0174-fast-forward-clock-and-speed-overlay.patch` | Keep the virtual clock continuous across every scale change (fixing audio/timer stalls on return to 1×), convert virtual-clock deadlines to host poll timeouts, coalesce speed requests in one path, pace the APU frame loop at the virtual-clock rate while muting host audio and releasing the APU lock across voice-worker dispatch, cycle Space through 4× → 8× → 1×, and draw a core speed badge (`Fast-forward x4`/`x8`, brief `Normal speed (1x)`) | `include/system/cpu-timers.h`, `system/cpus.c`, `util/qemu-timer.c`, `stubs/cpus-virtual-clock.c`, `ui/xemu.c`, `ui/xemu-run.h`, `ui/xemu-overlay.cc`, `hw/xbox/mcpx/apu/apu.c`, `hw/xbox/mcpx/apu/monitor.c`, `hw/xbox/mcpx/apu/vp/vp.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-speed.c`, `xgrid-core/abi/xgrid-core.c`, `xgrid-core/display/xgrid-speed.h`, `xgrid-core/input/xgrid-input-state.c` |

| `0175-xemu-0.8.141-nv2a-updates.patch` | Port the xemu 0.8.141 NV2A updates: OpenGL/Vulkan logic ops, YB16YA16 texture formats with border-color conversion and pixel-shader decoding, degenerate triangle/line suppression, PGRAPH context vertex-shader constant save/restore, Vulkan occlusion queries kept inside the render pass, compute workgroup-size loop fix, uniform-copy fast path and `glslang` 16.7.0 | `hw/xbox/nv2a/nv2a_regs.h`, `hw/xbox/nv2a/pgraph/gl/constants.h`, `gl/display.c`, `gl/draw.c`, `gl/renderer.h`, `gl/surface.c`, `gl/texture.c`, `glsl/geom.c`, `glsl/psh.c`, `glsl/psh.h`, `pgraph.c`, `pgraph.h`, `rdi.c`, `texture.c`, `vk/constants.h`, `vk/draw.c`, `vk/glsl.h`, `vk/instance.c`, `vk/renderer.h`, `vk/surface-compute.c`, `vk/texture.c`, `subprojects/glslang.wrap`, `tests/unit/meson.build`, `tests/unit/test-xgrid-shaders.c` |
| `0180-auto-frame-limit-cache-stats.patch` | Add Auto frame-limit resolution from the active display refresh with display/fullscreen refresh re-reads, OpenGL/Vulkan shader and Vulkan pipeline cache hit, miss, compile and eviction counters, and atomic WASAPI underrun accounting | `audio/wasapiaudio.c`, `hw/xbox/nv2a/debug.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `ui/xemu.c` |
| `0182-xbox-dvd-authentication.patch` | Answer the Xbox DVD authentication commands: MODE SENSE(10) page `0x3e` and READ DVD STRUCTURE at address `0xff02fdff` (layer `0xfe`) with the authenticated partition state and a security sector signed under the core's compatibility key; add the native unit test | `hw/ide/atapi.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-dvd-auth.c` |
| `0183-xbox-ram-init-pattern.patch` | Fill cold guest RAM with a deterministic non-zero pattern (`0xcd`) instead of zero, matching the non-zero cold-boot RAM of a console | `hw/xbox/xbox.c` |
| `0184-xbox-dvd-challenge-response.patch` | Complete the Xbox DVD security challenge/response flow: per-drive MODE SELECT(10)/MODE SENSE(10) page `0x3e` state, an encrypted synthetic Sphinx challenge table in the READ DVD STRUCTURE security sector, DMA and PIO data-out handling, and the native challenge test | `hw/ide/atapi.c`, `hw/ide/core.c`, `hw/ide/ide-internal.h`, `include/hw/ide/ide-dev.h` |
| `0185-pal50-video-timing.patch` | Derive the guest vblank interval from the VGA CRTC vertical total (50 Hz for 625-line PAL50 modes, 60 Hz otherwise) and expose the NV2A refresh interval to the vblank thread | `hw/xbox/nv2a/nv2a.c`, `hw/xbox/nv2a/nv2a.h`, `ui/xemu.c` |
| `0186-nv2a-watchlist-edge-cases.patch` | Port NV2A watchlist edge fixes: hold guest `DMA_GET`/`DMA_PUT` reads while a non-zero `NO_OPERATION` trap interrupt is pending (`#3170`), use the last referenced vertex as the provoking element for out-of-order `DRAW_ARRAYS` (`#3118`), clamp general-combiner outputs to `[0,1]` for non-R0/R1 destinations (`#3091`), and clamp PVIDEO input edges to edge texels (`#2434`) | `hw/xbox/nv2a/nv2a_int.h`, `hw/xbox/nv2a/pfifo.c`, `hw/xbox/nv2a/user.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `hw/xbox/nv2a/pgraph/gl/draw.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/glsl/psh.c`, `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/vk/display.c` |
| `0187-pvideo-overlay-1.patch` | Implement PVIDEO overlay 1 in the GL and Vulkan display paths from both overlay register sets (shared color key, two textures/descriptors and shader branches), and invalidate both overlay scanline ranges | `hw/xbox/nv2a/pvideo.c`, `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0188-nv2a-vsh-exceptional-values.patch` | Implement the hardware exceptional-value rules in the programmable vertex-shader GLSL generator: vectorized MAC arithmetic, sign-magnitude comparisons and MIN/MAX, ARL constant bounds, RCP/RCC/RSQ special values, and conditional EXPP/LOGP/LIT approximation tables; update the shader test target | `hw/xbox/nv2a/pgraph/glsl/vsh-prog.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-shaders.c` |
| `0189-nv2a-pvideo-size-in-reset.patch` | Remove the PVIDEO `SIZE_IN` `0xFFFFFFFF` implicit stop so input size derives from `SIZE_OUT` and `DS_DX`/`DT_DY`, store and read back `NV_PMC_ENABLE`, and reset PVIDEO when its enable bit is cleared; extend the PVIDEO test | `hw/xbox/nv2a/nv2a_regs.h`, `hw/xbox/nv2a/nv2a_int.h`, `hw/xbox/nv2a/nv2a.c`, `hw/xbox/nv2a/pmc.c`, `hw/xbox/nv2a/pvideo.c`, `tests/unit/test-xgrid-pvideo.c` |

| `0190-nv2a-clip-and-depth-clipping.patch` | Implement class `0x19` clip rectangles for 2D image blits in the OpenGL and Vulkan paths, fixed-function depth clipping with the pixel-shader `SET_CLIP_MIN`/`MAX` range, and legacy `CLAMP_OGL` edge/border blending; add clip and shader tests | `hw/xbox/nv2a/nv2a_regs.h`, `hw/xbox/nv2a/nv2a.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/blit-clip.h`, `hw/xbox/nv2a/pgraph/gl/blit.c`, `hw/xbox/nv2a/pgraph/vk/blit.c`, `hw/xbox/nv2a/pgraph/glsl/psh.h`, `hw/xbox/nv2a/pgraph/glsl/psh.c`, `hw/xbox/nv2a/pgraph/glsl/shaders.c`, `hw/xbox/nv2a/pgraph/glsl/vsh.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-shaders.c`, `tests/unit/test-xgrid-pgraph.c` |
| `0192-nv2a-gl-zpass-query-pool.patch` | Pool OpenGL Z-pass query objects and grow the active-query array geometrically instead of allocating and reallocating on every draw; recycle completed and cleared queries, keep report arrays independent, and release all query storage on snapshot reset and shutdown | `hw/xbox/nv2a/pgraph/gl/draw.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/reports.c` |
| `0193-nv2a-gl-resource-fences.patch` | Replace OpenGL flip-time `glFinish` and the two display-publication completion waits with shared-context GL fences: wait on the upload fence in the display context, publish the display-draw fence through the frame surface, wait in the window context before sampling/readback, and retain fence ownership across mailbox release | `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `ui/xemu.c` |
| `0194-nv2a-vk-async-pipeline-cache.patch` | Snapshot the Vulkan pipeline cache into a scratch cache and serialize and write it on a worker thread so the render thread only performs a brief merge; flush the newest cache synchronously on shutdown before destroying it | `hw/xbox/nv2a/pgraph/vk/draw.c` |
| `0195-core-stats-overlay.patch` | Add the core-drawn 5DO-style stats overlay (rolling presented-frame cadence window, nearest-rank percentiles, dropped-frame count, stage/audio/host lines and a frame-time graph with target and late-frame markers) | `ui/xemu-overlay.cc`, `tests/unit/meson.build` |
| `0196-nv2a-vk-async-spirv-cache.patch` | Write generated Vulkan SPIR-V cache files on a worker thread through a bounded queue so shader compilation no longer blocks the render thread on disk I/O; drain queued writes on shutdown | `hw/xbox/nv2a/pgraph/vk/cache.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c` |
| `0197-nv2a-vk-pipeline-prewarm.patch` | Record the Vulkan pipeline states a title uses, persist the bounded list during play, and build the recorded pipelines and their shader modules on low-priority background workers in the next session from disk-cached SPIR-V, handing ready pipelines to the render thread without polluting the LRU until used | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c` |
| `0198-nv2a-vk-dynamic-state-gpl.patch` | Move pipeline state to extended dynamic state and dynamic vertex input, and build pipelines from cached graphics-pipeline-library parts | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0199-nv2a-vk-hybrid-shaders.patch` | Draw supported programmable NV2A states with a generic interpreter pipeline (vertex steps and pixel combiner in a storage-buffer config) while specialized Vulkan pipelines build asynchronously on prewarm workers, then swap to the specialized pipeline; keep a synchronous specialized fallback if the interpreter pipeline cannot be created | `hw/xbox/nv2a/pgraph/glsl/interp.c`, `hw/xbox/nv2a/pgraph/glsl/interp.h`, `hw/xbox/nv2a/pgraph/glsl/meson.build`, `hw/xbox/nv2a/pgraph/glsl/vsh-prog.c`, `hw/xbox/nv2a/pgraph/glsl/vsh-prog.h`, `hw/xbox/nv2a/pgraph/glsl/vsh.c`, `hw/xbox/nv2a/pgraph/vk/buffer.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c` |
| `0200-nv2a-vk-debug-overrides.patch` | Add debug-only Vulkan capability and driver-quirk overrides: parse `-name` capability disables and `+name`/`-name`/`all` quirk overrides from `display.vulkan.debug_caps`/`debug_quirks` or environment, resolve driver-default workarounds, apply them to extension/feature selection, hybrid interpreter, display tiling and present paths, and log the effective configuration; add the parser unit test | `config_spec.yml`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/meson.build`, `hw/xbox/nv2a/pgraph/vk/overrides.c`, `hw/xbox/nv2a/pgraph/vk/overrides.h`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-vk-overrides.c` |
| `0201-nv2a-vk-async-flip-stall.patch` | Leave the Vulkan `FLIP_STALL` frame-boundary submit in flight instead of waiting its fence on the guest/PFIFO thread; reap the deferred fence when the command buffer is reused and poll it non-blockingly while ZPASS reports are pending | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/reports.c` |
| `0202-nv2a-vk-async-aux-submissions.patch` | Replace Vulkan auxiliary `vkQueueSubmit` + `vkQueueWaitIdle` with an 8-slot fenced command-buffer ring and ranged staging-source arena; overlap texture, surface, PVIDEO and dummy uploads, wait only on the producing fence for host readbacks, and drain auxiliary slots at resource teardown and finalize | `hw/xbox/nv2a/pgraph/vk/command.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/surface.c`, `hw/xbox/nv2a/pgraph/vk/texture.c` |
| `0203-nv2a-vk-display-timeline-handoff.patch` | Enable timeline semaphores where available, replace the Vulkan display command buffer/fence/descriptor set with a 4-slot ring, track display image layout, publish frame readiness through a monotonic timeline value in the frame surface ABI, and remove per-frame renderer/presenter host display-fence waits with host-fence fallback | `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/instance.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0204-nv2a-vk-lazy-growing-buffers.patch` | Allocate Vulkan storage buffers lazily and grow them geometrically to observed high-water marks, map host buffers persistently, allocate compute buffers only for depth/stencil paths, defer the vertex RAM mirror copy until first vertex use, and flush/invalidate only used ranges instead of whole allocations | `hw/xbox/nv2a/pgraph/vk/buffer.c`, `hw/xbox/nv2a/pgraph/vk/command.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `hw/xbox/nv2a/pgraph/vk/surface.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `hw/xbox/nv2a/pgraph/vk/vertex.c` |
| `0205-nv2a-lazy-lru-cache-pools.patch` | Add optional geometric growth to the LRU free pool before eviction, start the OpenGL shader/module caches and Vulkan module cache small and grow in chunks to a configurable 50k-entry cap, and create OpenGL element-cache buffers in growing chunks instead of 50,000 eagerly at startup | `include/qemu/lru.h`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/gl/vertex.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c` |
| `0206-pvideo-overlay-dirty-upload-cache.patch` | Add a dedicated PVIDEO VRAM dirty-logging client, mark GPU surface/blit writes for it, and track per-overlay source metadata/color-key plus dirty pages in renderer upload caches so unchanged overlays skip conversion and GPU upload; reuse an OpenGL conversion scratch buffer | `include/exec/ramlist.h`, `system/memory.c`, `system/physmem.c`, `hw/xbox/nv2a/nv2a.c`, `hw/xbox/nv2a/pgraph/gl/blit.c`, `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/vk/blit.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/surface.c` |
| `0207-pvideo-vga-async-locked-conversion.patch` | Track VGA surface update generations from the display listener, split the Vulkan VGA present into a two-phase begin/end so frame conversion runs in a per-display-slot persistent mapped staging buffer outside `pgraph.lock`, acquire only one display slot instead of draining all slots, reuse cached display frames when unchanged, and add a reusable caller-buffer RGBA8 conversion helper | `hw/xbox/nv2a/nv2a.h`, `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `ui/xemu.c` |
| `0208-presentation-update-gating.patch` | Add NV2A display-update, renderer-state and guest-flip generations with a condition wait, expose a non-rendering active-3D-surface query, gate window/pixel presentation on new guest frames, VGA dirty updates, renderer state flushes and forced capture/overlay/settings refresh instead of spinning duplicate frames while keeping the counters-only benchmark sink continuous, and reuse a cached, dirty-tracked OpenGL VGA fallback texture | `hw/xbox/nv2a/nv2a.h`, `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/pgraph.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `ui/xemu.c` |
| `0209-presentation-frame-mailbox-ownership.patch` | Acquire the fallback GL/Vulkan framebuffer surface from the frame mailbox so the published display fence and image stay owned until the presenter releases them, instead of returning the renderer's current fence directly and letting the next publish delete it under a waiting presenter | `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c` |
| `0210-nv2a-gl-shader-preload-worker.patch` | Validate OpenGL shader cache records through a bounded XGrid parser, preload cached fixed-function/programmable programs in the background on a shared GL context with render-request priority, replace per-shader cache-writer threads with one bounded worker and job queue, wait on KHR/ARB parallel shader compile completion, and keep the shader cache mutex out of compile, bind and disk paths | `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `tests/unit/meson.build`, `tests/unit/test-xgrid-shader-cache.c` |
| `0211-nv2a-gl-report-poll-unlocked.patch` | Poll OpenGL ZPASS report completion outside `pfifo.lock`, wait on one report fence with command flushing instead of checking every query each wakeup, retain query-availability fallback, and add a native report completion test | `hw/xbox/nv2a/pfifo.c`, `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/reports.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `tests/xbox/meson.build`, `tests/xbox/gl_reports/meson.build`, `tests/xbox/gl_reports/test-nv2a-gl-reports.c` |
| `0212-nv2a-vk-report-pool-async-drain.patch` | Pool Vulkan ZPASS query report nodes and preallocate the query result buffer, remove per-drain result allocation and blocking query-result waits, and defer report STALLED submission/fence polling so report completion does not synchronously drain the GPU | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/reports.c`, `tests/xbox/meson.build`, `tests/xbox/vk_reports/meson.build`, `tests/xbox/vk_reports/test-nv2a-vk-reports.c` |
| `0213-nv2a-vk-uniform-cache-and-descriptor-pools.patch` | Cache Vulkan shader uniform values and dirty changes from shader state/register maps, upload only changed stage UBOs and config, bind the UBOs with dynamic offsets so uniform-only changes reuse descriptor sets, grow descriptor-set storage in chunked pools instead of draining at 1024 sets, skip redundant descriptor binds, invalidate the cache on shader eviction/post-load, and add a native uniform/descriptor test | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `tests/xbox/meson.build`, `tests/xbox/vk_uniforms/meson.build`, `tests/xbox/vk_uniforms/test-nv2a-vk-uniforms.c` |
| `0214-nv2a-vk-framebuffer-cache.patch` | Replace the 50-entry Vulkan framebuffer array and per-fence-wait destruction with a keyed LRU framebuffer cache, generation-protected eviction, and image-view purge on surface destruction so steady-state frames reuse framebuffers without draining the GPU | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/surface.c` |
| `0215-nv2a-vk-fan-index-staging.patch` | Generate Vulkan fan/polygon indices directly into the mapped index staging ring, removing per-draw temporary index allocations/copies in draw arrays, inline elements, inline buffer and inline array paths | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/vertex.c` |
| `0216-nv2a-vk-spv-cache-worker.patch` | Add a bounded in-memory SPIR-V cache shared by shader creation and pipeline prewarm, use lightweight keyed hashes instead of full-GLSL SHA on the render path, split disk lookup/SHA and glslang compilation onto dedicated workers with foreground queue priority, avoid cache payload double copies and writer-lock copies, and add SPIR-V cache worker tests | `hw/xbox/nv2a/pgraph/vk/cache.c`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/glsl.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `tests/xbox/meson.build`, `tests/xbox/vk_spv_cache/meson.build`, `tests/xbox/vk_spv_cache/test-nv2a-vk-spv-cache.c`, `tests/xbox/vk_uniforms/test-nv2a-vk-uniforms.c` |
| `0217-nv2a-vk-interpreter-pipeline-cache.patch` | Add a bounded canonical interpreter pipeline cache keyed by the remaining static render-pass/blend/write-mask/polygon/primitive state, reuse shared interpreter pipelines across equivalent pipeline bindings, prewarm unique interpreter variants from recorded usage ahead of specialized jobs, prioritize pipeline usage snapshots by recency, and add interpreter pipeline cache tests | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/meson.build`, `hw/xbox/nv2a/pgraph/vk/pipeline-cache.c`, `hw/xbox/nv2a/pgraph/vk/pipeline-cache.h`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `tests/xbox/meson.build`, `tests/xbox/vk_pipelines/meson.build`, `tests/xbox/vk_pipelines/test-nv2a-vk-pipeline-cache.c` |
| `0218-nv2a-vk-offload-cache-snapshots.patch` | Move Vulkan pipeline-cache snapshot creation/merge/serialization and pipeline-usage snapshot building off the render thread onto the cache saver worker, serialize live pipeline-cache access with a mutex across render pipeline creation and worker merge, protect usage persistence with a generation counter, and persist final pipeline/usage caches at shutdown | `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/surface-compute.c` |
| `0219-nv2a-texture-upload-conversion-hash.patch` | Reuse texture upload scratch and decode/convert/unswizzle directly into mapped staging without per-level allocations or heap `VkBufferImageCopy` arrays, add in-place conversion/S3TC helpers and row-wise YUY2/UYVY/I8/R6G5B5 conversion, skip full-texture hashing on unconditional uploads and after repeated content changes, and add texture processing tests | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/s3tc.c`, `hw/xbox/nv2a/pgraph/s3tc.h`, `hw/xbox/nv2a/pgraph/texture.c`, `hw/xbox/nv2a/pgraph/texture.h`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `tests/xbox/meson.build`, `tests/xbox/texture_processing/meson.build`, `tests/xbox/texture_processing/test-nv2a-texture-processing.c` |
| `0220-nv2a-surface-download-batch.patch` | Batch Vulkan surface downloads into shared aligned staging slices with one auxiliary submit/wait and reusable swizzle scratch, batch OpenGL surface downloads through a persistent PBO pool and reusable swizzle/scale scratch, reuse the readback scratch in the GL surface-to-texture fallback, and make `glo_readpixels()` row flipping allocation-free | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/thirdparty/gloffscreen/common.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/surface.c` |
| `0221-nv2a-gl-texture-state-cache.patch` | Cache the OpenGL render-context active texture unit and per-unit/per-target texture bindings, skip unchanged binds and parameter applications, avoid clearing already-zero disabled stages, cache maximum anisotropy in texture bindings, and route texture/surface bind, delete and upload paths through the cache | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/gl/texture.c` |
| `0222-nv2a-dynamic-state-caching.patch` | Share uniform dirty-mask generation between Vulkan and OpenGL, gate OpenGL uniform value generation/upload by dirty registers and cached values, clear the GL dirty map after uniform updates, add generation-tracked Vulkan dynamic vertex-input caching, reject stale GL uniform caches on snapshot post-load, and update Vulkan uniform tests for the shared helpers | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/glsl/shaders.c`, `hw/xbox/nv2a/pgraph/glsl/shaders.h`, `hw/xbox/nv2a/pgraph/vk/draw.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `hw/xbox/nv2a/pgraph/vk/vertex.c`, `tests/xbox/vk_uniforms/test-nv2a-vk-uniforms.c` |
| `0223-nv2a-gl-single-context-display.patch` | Run the OpenGL display pass in the render context instead of a dedicated display context, removing per-frame context switches and the cross-context upload fence/wait, route display texture binds through the render-context cache, restore renderer bindings and cached draw state after the display pass, and update the presentation fence comment | `hw/xbox/nv2a/pgraph/gl/display.c`, `hw/xbox/nv2a/pgraph/gl/draw.c`, `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/renderer.h`, `ui/xemu.c` |
| `0224-nv2a-surface-scale-scratch.patch` | Add shared SIMD surface row expand/shrink helpers, reuse persistent OpenGL upload/download scratch arenas, read padded linear surfaces directly through `GL_UNPACK_ROW_LENGTH`, unswizzle Vulkan uploads directly into the staging mapping, remove the legacy scale buffer field, and test factors 1-8 across pixel sizes | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/surface.c`, `hw/xbox/nv2a/pgraph/pgraph.h`, `hw/xbox/nv2a/pgraph/texture.c`, `hw/xbox/nv2a/pgraph/texture.h`, `hw/xbox/nv2a/pgraph/vk/surface.c`, `tests/xbox/texture_processing/test-nv2a-texture-processing.c` |
| `0225-ui-pixel-sink-readback-reuse.patch` | Reuse a grow-only CPU readback buffer for full-pixel display sink publication and frame hashing, copy Vulkan readback rows directly into destination order, and link the frame conversion helper into the display unit tests | `ui/xemu.c`, `tests/unit/meson.build` |
| `0226-util-poll-near-ms-sleep.patch` | Let near-millisecond non-`ppoll` poll deadlines sleep in `g_poll` when millisecond rounding would overshoot by at most 250 microseconds instead of busy-spinning a CPU core | `util/qemu-timer.c` |
| `0227-nv2a-gl-uniform-cache-per-binding.patch` | Set OpenGL texture sampler uniforms on program creation and first bind instead of every switch, cache recent uniform values in a bounded per-binding slot table so programs compare against their own last upload (re-evaluating PSH uniforms on a program switch so other bindings cannot leave them stale), skip GL error polling on compare-only uniform passes, and invalidate slots on snapshot load and shader-cache init/eviction | `hw/xbox/nv2a/pgraph/gl/renderer.h`, `hw/xbox/nv2a/pgraph/gl/shaders.c`, `hw/xbox/nv2a/pgraph/gl/surface.c` |
| `0228-nv2a-gl-batch-error-checks.patch` | Drain the OpenGL error queue once per guest flip and at renderer finalization instead of polling `glGetError()` after every hot uniform upload in release builds; development builds keep the immediate batch check | `hw/xbox/nv2a/pgraph/gl/renderer.c`, `hw/xbox/nv2a/pgraph/gl/shaders.c` |
| `0229-nv2a-vk-vga-display-orientation.patch` | Do not publish a VGA-uploaded display image through the native 3D mailbox path when no 3D surface rendered, so the VGA fallback keeps presenting it upright instead of the presenter vertically flipping top-down VGA rows | `hw/xbox/nv2a/pgraph/vk/renderer.c` |
| `0230-nv2a-vk-aux-slot-not-ready.patch` | Treat `VK_NOT_READY` from `vkGetFenceStatus` as a busy auxiliary slot instead of a fatal `VK_CHECK`, so a full ring waits only on the slot it reuses | `hw/xbox/nv2a/pgraph/vk/command.c` |
| `0231-ui-recording-capture-skip.patch` | Advance the recording/replay sample schedule when a due frame capture cannot start instead of keeping the render loop forced on duplicate presentations | `ui/xemu.c` |
| `0232-nv2a-vk-display-sync-integrity.patch` | Do not publish a stale display image when no 3D surface rendered or while a VGA upload owns the image, and report whether display rendering produced a new image | `hw/xbox/nv2a/pgraph/vk/display.c`, `hw/xbox/nv2a/pgraph/vk/renderer.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0233-tcg-i386-p3-recip-rsqrt.patch` | Replace exact softfloat SSE reciprocal and reciprocal-square-root helpers with the Pentium III table approximations used by `RCPSS/RCPPS/RSQRTSS/RSQRTPS` | `target/i386/ops_sse.h` |
| `0234-ui-presentation-extras.patch` | Add signed overscan, per-edge cropping, FXAA, GPU box downsampling and host-forced anisotropic filtering to the OpenGL and Vulkan presentation paths | `config_spec.yml`, `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `ui/xemu.c`, `ui/xemu-present.cc`, `ui/xemu-vk-present.cc` |
| `0235-ui-shader-presets.patch` | Add `display.quality.shader_preset`/`shader_preset_params`, accept string keys in `-xgrid-config`, load TOML shader preset settings, and add the optional librashader Vulkan preset chain with a DAC/crop/overscan prepass, parameter tuning, runtime/executable-relative library lookup and fallback to the built-in filter | `config_spec.yml`, `ui/xemu.c`, `ui/xemu-vk-present.cc` |
| `0236-present-cadence-stats.patch` | Publish the rolling presented-frame cadence (frames and p50/p95/p99/max/mean intervals) through the core overlay atomics for `STATS` version 10 | `ui/xemu-overlay.cc`, `ui/xemu-overlay.h` |
| `0237-nv2a-vk-gpl-header-compat.patch` | Define the Vulkan graphics-pipeline-library constants and types when building against headers that predate `VK_EXT_graphics_pipeline_library` | `hw/xbox/nv2a/pgraph/vk/renderer.h` |
| `0238-ui-shader-preset-dlopen-sentinel.patch` | Cast the `g_build_filename` varargs sentinel when opening the librashader candidate path | `ui/xemu-vk-present.cc` |
| `0239-pgraph-test-heap-lru.patch` | Allocate the 1 MiB pgraph LRU test fixture on the heap so the Windows ARM64 1 MiB stack reserve is not exceeded | `tests/unit/test-xgrid-pgraph.c` |
| `0240-util-windows-clock-fast-path.patch` | Convert Windows QueryPerformanceCounter ticks with a cached nanoseconds-per-tick multiplier when the QPC frequency divides one second, and fall back to an exact seconds/remainder split instead of 128-bit multiply-divide | `include/qemu/timer.h`, `util/qemu-timer-common.c` |
| `0241-util-poll-hybrid-wait.patch` | Replace the Windows short-poll spin with a waitable-timer sleep plus a 250-microsecond final spin while keeping the existing near-millisecond sleep on non-Windows | `util/qemu-timer.c` |
| `0242-core-i386-mmu-modes.patch` | Size the per-CPU TLB arrays for the Xbox i386 target's eight MMU modes instead of the upstream all-target maximum of 22 | `include/hw/core/cpu.h` |
| `0243-physmem-dirty-single-page.patch` | Add single-page dirty-bitmap fast paths that take one RCU read guard and test or set the word bit directly, skip already-set bits, and check all dirty clients in one read-locked pass | `system/physmem.c` |
| `0244-apu-voice-worker-wake.patch` | Give each voice worker its own condition and explicit index, wake only workers with queued voices, skip idle timing/clock calls, and complete the startup barrier through per-worker state | `hw/xbox/mcpx/apu/vp/vp.c`, `hw/xbox/mcpx/apu/vp/vp.h` |
| `0245-dsp-interpreter-hot-path.patch` | Compute the DSP 56-bit multiply in 64-bit arithmetic, load the current PRAM instruction directly in the dispatch loop, and cache resolved emulator handlers per PRAM address | `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.h` |
| `0246-ui-presentation-flip-overscan.patch` | Keep downstream Vulkan presentation passes from flipping intermediate targets again and make the preset downsample footprint follow positive overscan cropping | `ui/xemu-vk-present.cc` |
| `0247-ui-overlay-cadence-seqlock.patch` | Publish the rolling presented-frame cadence through a seqlock so `STATS` reads a coherent set of percentile fields | `ui/xemu-overlay.cc` |
| `0248-util-poll-nt-delay.patch` | Use `ntdll` `NtDelayExecution` for the Windows short poll wait instead of a leaked per-thread waitable-timer handle | `util/qemu-timer.c` |
| `0249-core-eeprom-profile-fields.patch` | Add masked video aspect/HDTV/PAL-60, audio mode/AC-3/DTS and DVD-region fields to the EEPROM profile, update checksums only for the fields changed, preserve untouched user bits and identity, and register the EEPROM unit test | `config_spec.yml`, `hw/xbox/eeprom_generation.c`, `hw/xbox/eeprom_generation.h`, `system/vl.c`, `tests/unit/meson.build` |
| `0250-folder-games.patch` | Route an extracted game folder or its `default.xbe` to the `xgridfolder` block driver with the executable as the file child, and register the folder unit test | `system/vl.c`, `tests/unit/meson.build` |
| `0251-core-xblc-peripheral.patch` | Attach the Xbox Live Communicator as peripheral type `2` on controller expansion slots, add `[audio.xblc]` microphone/earpiece enable and gain settings, open the host streams lazily, deliver one 1 ms frame of samples with silence fill and bounded queues, and accept the AGC control request | `config_spec.yml`, `hw/xbox/xblc.c`, `ui/xemu-input.c`, `ui/xemu-input.h` |
| `0252-core-controller-types.patch` | Add steering-wheel (`usb-xbox-wheel`, subtype `0x10`), light-gun (`usb-xbox-lightgun`, subtype `0x50`) and Capcom Steel Battalion (`usb-xbox-steel-battalion`, type `0x80`, 26-byte input/22-byte lights output) XID devices; build 20-byte gamepad/light-gun and 26-byte SBC reports; accept light-gun calibration without an offset; expose the pointer over the core picture to light-gun and SBC aim; accept the new port driver names and register the XID report and light-gun state tests | `hw/xbox/xid.c`, `hw/xbox/xid.h`, `hw/xbox/xid-gamepad.c`, `ui/xemu-input.c`, `ui/xemu-input.h`, `tests/unit/meson.build` |
| `0253-ui-subframe-presentation.patch` | Schedule librashader subframes for the CRT beam simulator: feed `total_subframes`/`current_subframe`, cache the preset input for cached subframe and rescan presents, drive the Vulkan present loop at display refresh while the beam preset fits, and register `test-xgrid-subframe` | `tests/unit/meson.build`, `ui/xemu.c`, `ui/xemu-vk-present-stub.c`, `ui/xemu-vk-present.cc`, `ui/xemu-vk-present.h` |
| `0254-core-51-surround.patch` | Add the `[audio] surround` option, route the VP's six speaker mixbins and the GP's six speaker outputs (with a stereo fold) to a six-channel monitor ring, carry six-channel audio through the QEMU mixer and WASAPI/DirectSound/WAV backends, and fall back to stereo when an endpoint rejects six channels | `audio/audio.c`, `audio/audio_template.h`, `audio/mixeng.c`, `audio/mixeng.h`, `audio/mixeng_template.h`, `audio/rate_template.h`, `audio/dsound_template.h`, `audio/audio_win_int.c`, `audio/audio_win_int.h`, `audio/wasapiaudio.c`, `audio/wavaudio.c`, `config_spec.yml`, `hw/xbox/mcpx/apu/apu.c`, `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/apu_regs.h`, `hw/xbox/mcpx/apu/monitor.c`, `hw/xbox/mcpx/apu/vp/vp.c`, `hw/xbox/mcpx/apu/vp/vp.h`, `hw/xbox/mcpx/apu/dsp/gp_ep.c` |
| `0255-console-window-title.patch` | Title the separate core window `Console` so the shell can locate and keep it above the frontend | `ui/xemu.c` |
| `0256-core-review-fixes.patch` | Publish the pointer viewport only from the on-screen GL/Vulkan present paths so screenshots and recordings do not overwrite it; report the true length of XBLC capture IN packets and bound the unread capture queue with a timer; scale both halves of a mono mix sample by the mono volume; centre and add ignition/gears to the SBC fallback mapping and distinguish shared-sink data from fallback host pads | `audio/mixeng.c`, `hw/xbox/xblc.c`, `hw/xbox/xid.c`, `hw/xbox/xid.h`, `hw/xbox/xid-gamepad.c`, `ui/xemu-present.cc`, `ui/xemu-vk-present.cc` |
| `0257-input-mouse-capture.patch` | Add click-to-capture relative mouse mode for the core game window when the shell's mouse stick or mouse button bindings ask for it: forward relative motion and five button states through the shared input section's mouse record, consume the capturing click, release on Esc, focus loss or when the shell clears the request | `ui/xemu.c` |
| `0258-ui-shader-runtime-path-validation.patch` | Canonicalize the explicit `XGRID_LIBRASHADER` runtime path and require it to name an existing regular file before loading it, falling back to the beside-core and platform library search when the override is invalid | `ui/xemu-vk-present.cc` |
| `0259-cpu-clock-pace.patch` | Add the optional CPU clock cap (`[perf] cpu_clock = 'off'|'stock'|'boost'`) and its TCG instruction-budget path: translated blocks draw instructions from `icount_decr` and `cpu_loop_exec_tb` refills the budget against the 733 MHz or 1.4 GHz wall-clock deadline | `config_spec.yml`, `accel/tcg/translator.c`, `accel/tcg/cpu-exec.c`, `ui/xemu.c` |
| `0260-snapshot-container.patch` | Wrap the snapshot VM-state stream in XGrid's versioned compressed container (zlib + SHA-256 header) on save and decode/integrity-check it on load, falling back to raw streams for older snapshots; record the stored byte count and load snapshot metadata from the backing qcow2 file | `migration/savevm.c`, `ui/xemu-snapshots.c`, `ui/xemu-snapshots.h` |
| `0261-texture-packs.patch` | Add the NV2A texture-pack identity helper to the PGRAPH build and substitute replacement RGBA8 images/mip chains in the OpenGL and Vulkan texture paths, including a pack hash in the Vulkan texture key and identity view/shader component swizzles for overridden bindings; register the shared texture-pack unit test | `hw/xbox/nv2a/pgraph/gl/texture.c`, `hw/xbox/nv2a/pgraph/vk/texture.c`, `hw/xbox/nv2a/pgraph/vk/renderer.h`, `hw/xbox/nv2a/pgraph/vk/shaders.c`, `hw/xbox/nv2a/pgraph/meson.build`, `tests/unit/meson.build` |
| `0262-chihiro-direct-disc.patch` | Mount direct Chihiro sources in the core: probe cue/bin, CHD, ZIP and XBOXOG ISO sources for DIMM sizing, decrypt or synthesize the FATX image into the DIMM, read `boot.id` from the mounted buffer and re-read the source for snapshot deltas; add the `chihiro.roms.disc_key_path` setting and register the native source-mount test | `config_spec.yml`, `hw/xbox/xbox.c`, `hw/xbox/chihiro/chihiro.c`, `hw/xbox/chihiro/chihiro.h`, `tests/unit/meson.build` |
| `0263-apu-audio-accuracy.patch` | Keep the APU monitor's selected QEMU backend (including WAV capture and Null) feeding and pacing when no SDL playback endpoint opens, folding to stereo only when a stereo host stream actually opens; walk guest voice lists through a bounded, duplicate-free helper in the VP frame walk and multipass look-ahead and cap the voice work queue instead of asserting on malformed lists; run GP and EP through a shared bounded per-frame DSP runner (88,875 cycles per 32-sample frame) and spread EP execution across SE frames instead of one unbounded realtime loop; register the voice-list and DSP-run unit tests | `hw/xbox/mcpx/apu/monitor.c`, `hw/xbox/mcpx/apu/vp/vp.c`, `hw/xbox/mcpx/apu/dsp/gp_ep.c`, `tests/unit/meson.build` |
| `0264-chihiro-eeprom-profile.patch` | Apply the EEPROM console profile to an existing Chihiro `chihiro_eeprom.bin` as well as the Xbox EEPROM, preserving the debug security key, identity fields and untouched bits; extend the EEPROM key-version test to apply surround/AC-3 flags | `system/vl.c`, `tests/unit/test-xgrid-eeprom.c` |
| `0265-apu-dsp-lock-performance.patch` | Run the GP/EP DSP phase under a dedicated APU lock instead of the VP frame lock, release the BQL while guest APU MMIO waits on an APU mutex, and add inline interpreter fast paths for the hot 56-bit arithmetic, effective-address and data-space helpers so Dolby Digital/surround microcode stays real time without stalling presentation | `hw/xbox/mcpx/apu/apu.c`, `hw/xbox/mcpx/apu/apu_int.h`, `hw/xbox/mcpx/apu/vp/vp.c`, `hw/xbox/mcpx/apu/dsp/gp_ep.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_cpu.c`, `hw/xbox/mcpx/apu/dsp/interp/dsp_emu.c.inc` |
| `0266-disc-swap-request-event.patch` | Emit `DiscSwapRequest` (value 1) when the guest ejects the optical tray through the ATAPI start/stop command or writes the SMC tray-eject register, so the shell can prompt for the next playlist disc without changing guest-visible behavior | `hw/ide/atapi.c`, `hw/xbox/smbus_xbox_smc.c` |
| `0272-paused-snapshot-restore-runstate.patch` | Allow the paused/restore run-state transitions used when a snapshot is loaded while emulation is paused, so the restore notifies devices and returns to the paused state instead of aborting | `system/runstate.c` |

Later patch records are kept in the same directory; this table is selective and
the patch files are the authoritative provenance record.

Some files appear in more than one patch because they carry more than one
feature. The patch files are the provenance record for edits to existing
upstream files; new XGrid-native files are ordinary commits in this repository.

## New native modules

### `core/xgrid-core/`

| Path | What it adds |
| --- | --- |
| `abi/xgrid-core.c`, `abi/xgrid-core.h` | Core operations behind the command handlers (playback, save states, discs, memory units, host audio, guest memory and statistics) plus the statistics/status wire types. There is no exported C entry point. |
| `abi-baseline.json` | Version and upstream commit checked by `scripts/core-baseline.ps1`. |
| `block/xgrid-iso.c` | Shared XDVDFS descriptor search and XGD game-partition offset detection. |
| `block/xgridiso.c` | ISO/XISO block driver that maps the game partition to LBA 0. |
| `block/xgrid-decode-cache.c`, `.h` | Bounded multi-block decoded cache with hash-indexed lookup, free-list allocation, O(1) LRU eviction and guest-priority sequential read-ahead cancellation shared by the CHD, CCI and ZArchive drivers. |
| `block/xgridchd.c` | CHD block driver, decoding hunks on demand through libchdr. |
| `block/xgridcci.c` | CCI block driver with LZ4 sectors through libCCI, split-part discovery and offset mapping. |
| `block/xgridzar.c` | ZArchive block driver; entry-form ISO or synthesized file-tree XDVDFS volume. |
| `block/xgrid-zar-image.c` | ZArchive decoder shared by the block driver and the media worker. |
| `block/xgrid-xdvdfs-image.c`, `.h` | Shared synthesized XDVDFS volume builder for file-tree ZArchives and extracted game folders. |
| `block/xgrid-folder-image.c`, `.h` | Extracted game folder reader backing `xgridfolder` and the media reader. |
| `block/xgridfolder.c` | Folder block driver exposing a directory with `default.xbe` as a synthesized XDVDFS disc. |
| `block/xgrid-mods.c`, `.h`, `block/xgrid-mod-image.c`, `.h` | Community mod overlay: `.ips` and Jay's Magic Patcher `.JMP` patches (including `APPEND:`) plus `mod.txt`/`files/` replacements, rebuilding the XDVDFS directory tree in memory for every disc driver. `mod.txt` also parses the `refresh:` vblank hint and `[$u\...]` title-update sections. |
| `block/xgrid-mods-runtime.c`, `.h` | Per-disc mod runtime state: probes the inserted disc, builds the mods plan and publishes the `refresh:` hint and resolved title-update read patches at boot, disc load and eject. |
| `block/xgrid-hdd-patches.c`, `.h` | Process-global hard-disk read patch store: overlaying, trimming on guest writes and replacing the title-update byte ranges. |
| `block/xgrid-hdd-mods.c`, `.h` | `xgridhddmods` block filter wrapping the hard disk: overlays title-update read patches, forwards writes (trimming replaced bytes), and builds the JSON `-drive` file option with a raw or qcow2 child. |
| `block/xgrid-title-update.c`, `.h` | Resolves `[$u\...]` mod lines against the title-update XBE in the hard disk's E: FATX partition and maps changed bytes to hard-disk offsets. |
| `cheats/xgrid-cheats.c`, `.h`, `cheats/xgrid-cheat-runtime.c`, `.h` | Per-title scripted cheat parsing, condition and pointer-expression evaluation, and core-side memory writes. |
| `chihiro/xgrid-chihiro-disc.c`, `.h` | Core-native Chihiro source mount: cue/bin (MODE1/2352 or MODE1/2048), MAME CHD (libchdr), ZIP (miniz) and XBOXOG ISO/XISO; parses ISO 9660 and key archives, verifies the key against the FATX magic, decrypts the DIMM image and synthesizes the FATX volume from an XBOXOG ISO. |
| `trainers/xgrid-trainers.c`, `.h`, `trainers/xgrid-trainer-helpers.h` | Xbox scene `.etm`/`.xbtf` trainer parsing, `.xbtf` unscrambling, option states and injection into a new preloaded XBE section before entry; guest `.xbtf` helper bytes from XBMC4Xbox (GPL-2.0-or-later). |
| `textures/xgrid-texture-packs.c`, `.h`, `textures/stb_image_impl.c` | Shared PNG/DDS replacement texture pack loader, canonical Xbox color format decoder, FNV-1a 64 identity, generated mip chains and canonical PNG dumps; compiled into both cores, with stb_image 2.30 vendored under `thirdparty/stb_image/`. |
| `media/` | Direct media readers, XDVDFS/XBE/FATX identity parsing, the one-thread media worker and the probe cache. |
| `media/xgrid-dvd-auth.c`, `media/xgrid-dvd-auth-core.c`, `media/xgrid-dvd-auth.h` | Xbox DVD authentication: MODE SENSE(10)/MODE SELECT(10) page `0x3e` challenge state, the encrypted synthetic Sphinx challenge table, the signed READ DVD STRUCTURE security sector, and the guest kernel public-key replacement. |
| `audio/xgrid-xblc.c`, `.h` | Xbox Live Communicator helpers: 1 ms frame sample counts for 8-24 kHz, vendor sample-rate lookup and gain clamping. |
| `audio/xgrid-voice-list.c`, `.h` | Bounded walk over the APU's 16-bit voice linked lists: stops at invalid handles, repeated voices (cycles) and all 256 voices, used by the VP frame walk and multipass look-ahead. |
| `audio/xgrid-dsp-run.c`, `.h` | Per-frame cycle-budgeted DSP execution loop with a no-progress guard, used by the GP and EP cores to prevent unbounded realtime runs. |
| `display/xgrid-display.c`, `.h` | Core-side presentation filter, colour/geometry and shader preset path/parameter selection (batched from lock-free settings snapshots), frame pacing and the headless shared-memory frame sink (`XGDS`). |
| `display/xgrid-video-timing.c`, `.h` | Guest VGA vertical-total and vblank refresh interval helpers (50 Hz for 625-line PAL50 modes, 60 Hz otherwise) and the active mod `refresh:` hint scaling. |
| `display/xgrid-pvideo.c`, `.h` | PVIDEO overlay register decoding and reset for both overlay buffers (geometry, scale, format and shared color key). |
| `display/xgrid-subframe.c`, `.h` | CRT beam simulator subframe scheduler: beam-preset detection, display-refresh fit and new-frame/subframe/rescan/hold decisions; covered by `test-xgrid-subframe`. |
| `display/xgrid-frame-capture.h`, `display/xgrid-frame-sink.c`, `.h` | Renderer-neutral frame surface, asynchronous capture lease and sink dispatch. |
| `diagnostics/xgrid-stats-overlay.c`, `.h` | Rolling presented-frame cadence window, nearest-rank percentile snapshot and 5DO-style stats overlay text format. |
| `input/xgrid-input.c`, `.h`, `input/xgrid-input-latency.c`, `.h` | Four-port shell input source (`XGDI`), one 56-byte record per Xbox pad (40-byte input including the shell publish timestamp + 16-byte rumble tail), a core-to-shell mouse record with relative motion, five buttons and a shell capture-request flag, the rolling shell-to-controller delivery latency window, plus the recorder/replayer hook. |
| `input/xgrid-input-record.c`, `.h` | `.xgin` input recorder and frame-aligned replayer for the four-pad stream. |
| `input/xgrid-xid.c`, `.h` | XID report builders for the gamepad, steering wheel, light gun and 26-byte Steel Battalion report, plus the seven-word SBC input-record packing. |
| `input/xgrid-lightgun.c`, `.h` | Light-gun pointer/controller aim, off-screen reload pulse and on-screen flag state. |
| `control/xgrid-control.c`, `.h` | Token-authenticated loopback control channel for the separate-process host. |
| `memory/xgrid-memory.c`, `.h` | RAM-only guest physical memory read/write and a polling hash for tools. |
| `record/xgrid-record-mp4.c`, `record/xgrid-mp4.c`, `record/xgrid-record-avi.c`, `record/xgrid-record-queue.c`, `.h` | Core-side H.264 MP4 writer with x264, MJPEG AVI fallback, PCM audio tracks, asynchronous capture leases and one bounded encode worker. |
| `presets/` | Bundled libretro slang CRT, beam simulator and video-signal presets (`crt/crt-guest-advanced.slangp`, `crt/crt-lottes.slangp`, `crt/crt-geom.slangp`, `subframe-bfi/crt-beam-simulator.slangp`, `signal/ntsc-composite.slangp`, `signal/ntsc-svideo.slangp`, `signal/ntsc-rf.slangp`, `signal/pal-composite.slangp`) with per-file notices and `README.md` provenance. |
| `thirdparty/libchdr/` | Vendored libchdr 0.3.0 and its LZMA decoder (BSD-3-Clause). |
| `thirdparty/libcci/` | Vendored libCCI 0.1, built against the host LZ4 (GPL-2.0-or-later). |
| `thirdparty/librashader/` | Vendored librashader 0.12.0 C headers (`librashader.h`, `librashader_ld.h`, MIT) for the dynamically loaded optional runtime (MPL-2.0; not linked or committed). |
| `thirdparty/stb_image_write/` | Vendored stb_image_write 1.16 baseline JPEG encoder and PNG writer (public domain or MIT). |
| `thirdparty/stb_image/` | Vendored stb_image 2.30 PNG decoder (public domain or MIT). |
| `meson.build` | Wires the drivers, display, input, recording and command channel into the same object set as the emulator. |

The block drivers share one game-partition detector. It probes offset `0` first
(optimized XISO) and then the retail XGD offsets `0x0FD90000`, `0x02080000`,
`0x89D80000` and `0x18300000` (XGD2, XGD3, XGD2 hybrid and XGD1 in the driver's
order). The descriptor is `MICROSOFT*XBOX*MEDIA`, also checked at its trailing
`0x7EC` position. The effect is that an image built for LBA 0 and a full Redump
image produce the same guest view: the game starts at LBA 0.

### Sega Chihiro

`core/hw/xbox/chihiro/` is a 34-file port of the xemu-Playtest-v2 /
XPSemu-Chihiro machine. It adds:

- the Chihiro machine and media board (`chihiro.c`, `chihiro-asic`, `chihiro-spd`);
- the 8051, MIPS and V850 helper processors, PIC, AN2131 USB and DES logic;
- JVS input and cabinet profiles (`chihiro-jvs`, `chihiro-cabinet.h`);
- HW210 and CRP-1231 card readers;
- Sega 838 and V257 drive boards, force feedback and steering-wheel effects;
- the netboard and linked-cabinet bridge;
- the media-board flash, baseboard EEPROM and optional network firmware paths.

The DIMM is memory-backed through `block/blkmemory.c` and
`include/block/blkmemory.h`, which are also new. The machine is selectable with
`sys.default_machine = 'chihiro'`, a Chihiro `.bin` image, a source opened
through **File → Open Chihiro GD-ROM...**, or the shell's `Enable Chihiro`
switch. It uses 128 MB of guest RAM, its own BIOS and no Xbox HDD.

Direct Chihiro sources (cue/bin, CHD, ZIP and XBOXOG ISO) are mounted by
`core/xgrid-core/chihiro/xgrid-chihiro-disc.c` instead of a shell-prepared
cache; the selected MAME key archive is passed through `[chihiro.roms]
disc_key_path`. The format and DES scheme follow the same MIT-licensed
`chihiro-netboot` reference as the managed converter.

Chihiro source keeps its original licenses (LGPL-2.0-or-later, with the PIC
LGPL-2.1-or-later and DES BSD-3-Clause); provenance is in
`core/xemu-patches/0018-core-chihiro.patch`,
`core/xemu-patches/0025-core-chihiro-gamepad-map.patch` and
`THIRD_PARTY_NOTICES.md`.

### Direct3D 11 (removed)

A native Direct3D 11 renderer lived in `core/hw/xbox/nv2a/pgraph/d3d11/` and
`pgraph/hlsl/` while the core was Windows-first. It was never enabled in a
release. It has been removed so the core keeps two portable GPU paths (OpenGL
and Vulkan) instead of maintaining a Windows-only third one; patch
`0058-d3d11-removal.patch` records the removal of its upstream hooks.

### Other new files

| File | Purpose |
| --- | --- |
| `block/blkmemory.c`, `include/block/blkmemory.h` | Memory-region-backed block driver used by the Chihiro DIMM. |
| `audio/wasapiaudio.c` | Windows Audio Session API backend with shared/exclusive output, endpoint selection, device-loss recovery, an underrun counter and core statistics. Shared mode offers a 10/20 ms `IAudioClient3` low-latency period with an event-gated refill and a 50 ms fallback; exclusive mode falls back to shared on format, access or period refusal. |
| `ui/xemu-run.h` | Fast-forward/shutdown entry points for the embedded core. |
| `hw/xbox/nv2a/pgraph/vk/cache.c` | Digest-checked on-disk cache for Vulkan pipelines and generated SPIR-V modules. |
| `hw/xbox/nv2a/pgraph/glsl/interp.c`, `.h` | Generic NV2A shader interpreter config packing and GLSL generators used for the Vulkan hybrid pipeline fallback. |
| `hw/xbox/nv2a/pgraph/vk/overrides.c`, `.h` | Debug-only Vulkan capability and driver-quirk override parser, defaults/override masks and log formatting. |
| `hw/xbox/nv2a/pgraph/texture-packs.c`, `.h` | NV2A canonical texture identity, optional canonical dump and replacement lookup shared by the OpenGL and Vulkan texture paths. |
| `tests/unit/test-xgrid-vk-overrides.c` | Unit test for the Vulkan debug override parser. |
| `tests/unit/test-xgrid-xblc.c` | Unit test for the Xbox Live Communicator sample-rate table, 1 ms frame sample counts and gain clamping. |
| `tests/unit/test-xgrid-xid.c` | Unit test for gamepad, light-gun and Steel Battalion report encoding and SBC input-record words. |
| `tests/unit/test-xgrid-lightgun.c` | Unit test for light-gun pointer/controller aiming and the off-screen reload pulse. |
| `tests/unit/test-xgrid-mixeng.c` | Unit test for the six-channel mixing-engine conversion, unused-channel clearing and per-channel volume. |
| `tests/unit/test-xgrid-subframe.c` | Unit test for CRT beam simulator subframe scheduling and display-refresh fitting. |
| `tests/unit/test-xgrid-mods.c` | Unit test for community mod overlay parsing (IPS, JMP with `APPEND:`, `mod.txt` with `refresh:` and `[$u\...]`), patch validation, in-memory disc overlay, the hard-disk patch store and title-update resolution. |
| `tests/unit/test-xgrid-trainers.c` | Unit test for `.etm`/`.xbtf` trainer parsing, `.xbtf` unscrambling, option states, helper-table patching and XBE entry/section injection. |
| `tests/unit/test-xgrid-texture-packs.c` | Unit test for canonical Xbox texture format decode, the FNV-1a RGBA texture hash, PNG/DDS loading with mip generation, pack priority, lazy damage handling and canonical dumps. |
| `tests/unit/test-xgrid-chihiro-disc.c` | Unit test for direct Chihiro source detection, cue/bin DES decryption, `.data`/`.pic` keys, CHD v5 tracks, ZIP-wrapped sources and XBOXOG ISO-to-FATX synthesis. |
| `tests/unit/test-xgrid-hdd-mods.c` | Unit test for the `xgridhddmods` block filter over a raw image: JSON drive option, node registration, read overlay, raw reads, partial reads and write trimming. |
| `tests/unit/test-xgrid-cheats.c` | Unit test for scripted cheat syntax, condition evaluation and core-side cheat execution. |
| `XEMU_VERSION`, `XEMU_COMMIT` | Lineage base release and commit markers. |
| `XEMU_REVIEWED_COMMIT` | Latest upstream commit reviewed for a selective port. |
| `dependencies.json`, `msys2-packages.lock` | Native dependency inventory and the Windows build-host package lock. |
| `GNUmakefile`, `XGrid.Xemu.Tree.csproj` | Build conveniences for the tracked tree and the solution anchor. |
| `xemu-patches/*.patch` | Provenance for edits to existing upstream files. |

## Behavior differences

### Process and window model

Upstream runs one `xemu` process with its own SDL window. XGrid keeps that
model: the Avalonia shell launches one `XGridCore.exe` (or `xemu` on Linux and
macOS) per session and talks to it over a token-authenticated loopback control
channel. The core owns the game window, the swapchain, the presentation filter
and every emulated pixel; the shell only locates and focuses the window.

The core has no library build and exports no C entry points. The historical
in-process DLL (patch `0007`), its loader workaround, fixed image base,
configurable thread stack and `sigsetjmp` shim have been removed. QEMU's global
state is single-use, so a fresh process is the isolation boundary: stopping the
session stops the process.

### Input

Upstream reads controllers through SDL. XGrid adds a 272-byte shared section
(`XGDI`) with four 56-byte pad records (40-byte input including a shell
monotonic publish timestamp plus a 16-byte rumble tail), a 16-byte core-to-shell
mouse record (accumulated relative motion, five button bits and a sequence
word) and a shell mouse-capture request word. When the core consumes a changed
pad sequence it records the publish-to-poll delay in a rolling 300-sample
window reported through `STATS`. The
shell publishes keyboard, mouse and host-pad state (SDL3 on every host,
including DirectInput/HID PlayStation pads, with native XInput fallback on
Windows) for players 1-4; the core binds a synthetic controller to each port
the keyboard did not take. The section is a Windows named mapping or a POSIX
shared-memory file. When the shell requests mouse capture, a click in the core
game window enters relative mouse mode and the core forwards motion and button
events until Esc, focus loss or the request clears. A Chihiro launch leaves the
sink empty and reads cabinet controls through the core's SDL path. Bindings are
not written into the core configuration.

The same input path feeds an optional `.xgin` recorder. It stores changed pad
samples with guest frame numbers and virtual-time offsets for display; version 2
headers also bind the core build, title ID and guest RAM hash at start, and
refuse a mismatch on replay. Replay feeds samples back ahead of the live section
at the same guest frames; bounded replay pauses at a timeline frame and rerecord
switches to a live tail recording. Snapshot restore while paused keeps the APU
quiesced and does not download stale GL surfaces into restored VRAM, so loaded
RAM is stable for determinism checks; snapshot save while paused uses the normal
NV2A pre/post save FIFO lock pairing instead of leaving the FIFO lock
inconsistent. The TAS studio timeline, markers, segment
export, core-drawn input display overlay and `FRAME HASH`/`MEMORY HASH`
determinism check build on these core operations. See
[Input recording and replay](../guides/input-recording.md).

The Chihiro path is separate: its JVS input, mouse/light-gun pointers, player 2
aim, card insertion and force feedback are implemented in `ui/xemu-input.c` and
the Chihiro devices. The shell deliberately disables its Xbox pad sink for a
Chihiro launch so the arcade USB bus is not claimed by a shell pad.

### Picture, filters and overlay

Upstream presents the core's picture directly and has no shell-owned filter
selection. XGrid keeps the picture in the core and adds:

- nearest, bilinear, scanline, CRT, sharp-bilinear, CRT-curved, bicubic,
  Lanczos, Scale2x, CRT slot, CRT shadow, CAS and FSR 1.0 presentation
  filters in the GPU final blit;
- final-blit brightness, contrast, saturation and gamma adjustments,
  FXAA, downsampling, integer scaling, signed overscan, per-edge cropping and
  optional Vulkan librashader `.slangp` shader presets with parameter tuning;
  the shell selects them through the `DISPLAY` commands and the core applies
  them to its own picture;
- the core has no menus, dialogs or other user interface; it draws the
  frame-rate, diagnostics and four-pad input display overlays itself when the
  shell selects them, and publishes guest and output frame
  rates, frame times, draw calls, VRAM, renderer and audio statistics through
  the `STATS` command for the shell's Activity page;
- a core-side presentation pacer with an unlimited or fixed frame-rate limit and
  optional skipping of missed presentation deadlines;
- a headless `XGDS` sink for frame counting;
- a core-side screenshot request that writes the PNG without the shell reading
  a frame.

The shell selects the filter/overlays/pacing through the `DISPLAY` commands (or
`XGRID_PRESENT_FILTER`/`XGRID_FPS_OVERLAY`/`XGRID_DIAGNOSTIC_OVERLAY`/
`XGRID_FPS_LIMIT`/`XGRID_FRAME_SKIP` for a separate process). Colour, geometry,
per-edge crop, FXAA, downsampling, host anisotropy and the optional Vulkan
shader preset path/parameters use the same `DISPLAY` and `CONFIG` commands, or
the `display.color`, `display.geometry` and `display.quality` sections of
`xemu.toml`, `XGRID_PRESET` / `XGRID_PRESET_PARAMS`, and the `present.preset` /
`present.preset-params` string settings. The librashader runtime is loaded
dynamically from `XGRID_LIBRASHADER`, beside the core, or the platform library
search and falls back to the built-in filter when absent. No shell frame canvas
or per-frame Avalonia copy exists.

### Playback

Upstream's run loop has no shell-facing pause/step/speed control. XGrid adds:

- pause/resume queued on the core's main loop;
- single-frame step while paused;
- a 1–8× speed multiplier that scales `QEMU_CLOCK_VIRTUAL`, the APU frame
  loop and the vblank pace together, so guest timers, the Xbox TSC and
  presentation all speed up; host audio is muted while scaled, and the APU lock
  is released across voice-worker dispatch so the guest keeps running; the
  virtual-clock scale uses a seqlock because timer/vCPU threads read it while the
  shell changes it, stays continuous at every scale change (including returning
  to 1x), converts virtual-clock timer deadlines to host poll timeouts, and
  draws a core speed badge (`Fast-forward x4`/`x8`, brief `Normal speed (1x)`);
- the loopback control channel, with the registered `XGrid.SetSpeed` window
  message as a fallback, so the separate process gets the same live speed
  control;
- a 50 ms fallback when no display sink is publishing frames.

The shell cycles 4× → 8× → 1× on `Space` or **Emulation → Fast-Forward** and
restores 1× on pause or session end. The core draws a speed badge over its
picture for the active multiplier and a brief normal-speed notice on return.

### Guest memory

Upstream has no host-facing memory API. XGrid adds RAM-only physical access for
trainers, achievement watchers, save editors and TAS tooling:

- `MEMORY_READ` and `MEMORY_WRITE` move at most 1 MiB per request through the
  core's main loop;
- `MEMORY_SIZE` reports the guest RAM size;
- `MEMORY_HASH` returns a 32-bit FNV-1a hash for polling change detection. It is
  not a CPU watchpoint;
- `FRAME_HASH` hashes the next presented core frame internally and returns only
  the 32-bit hash and geometry for deterministic TAS replay verification.

Addresses are validated against RAM, so MMIO and device windows cannot be
reached. The shell exposes the same calls through `ICoreMemory`; the control
channel carries chunked reads and writes.

`sys.mem_limit` also gains an experimental `256` value. The core maps the enum
explicitly to 64, 128 or 256 MB, so all three use the same machine path; 256 MB
is outside the default compatibility matrix.

### Media

Upstream reads ISO/XISO and raw block media. XGrid adds five drivers and a
shared detector:

| Format | Driver | Decode |
| --- | --- | --- |
| ISO/XISO | `xgridiso` | Direct, game partition mapped to LBA 0 |
| CHD | `xgridchd` | libchdr hunks on demand |
| CCI | `xgridcci` | libCCI + host LZ4 sectors; split parts discovered |
| ZArchive | `xgridzar` | zstd blocks; entry-form ISO or synthesized XDVDFS tree |
| Game folder | `xgridfolder` | Synthesized XDVDFS tables; host files read on demand |

`system/vl.c` chooses the driver from the extension or resolves a folder's
`default.xbe` to `xgridfolder`; the same drivers are used for the initial disc
and for a live disc change. All five drivers are read-only.

### Save states and snapshots

Upstream has its own snapshot UI. XGrid keeps the same QEMU/xemu snapshot
machinery but exposes it to the shell as four named slots and one automatic
session state. Requests are queued on the core's main loop because the block
layer and the GL thumbnail require that thread; the shell polls status. A
separate process reaches the same requests over the loopback control channel.

`0019` changes the all-device snapshot path to skip devices that cannot
snapshot. An explicit device list still gets the strict check. This is what lets
a Chihiro snapshot skip the writable DIMM interface and use its dedicated
`chihiro_snapshots.qcow2`.

### Audio

Upstream exposes QEMU audio backends. XGrid adds a DirectSound device GUID to the
QAPI options and passes it to `IDirectSound_Initialize`; the shell enumerates
devices and stores the GUID. XGrid also adds the `-audio-drivers` probe, which
lists the backends the binary actually registered before SDL/GL is initialized.

### Machine selection and Chihiro hardware

Upstream always boots the Xbox machine. XGrid adds:

- `sys.default_machine` (`auto`, `xbox`, `chihiro`) and `sys.last_machine`;
- Chihiro BIOS/media-board/EEPROM paths and a dedicated 128 MB launch;
- a FATX netboot image loaded into DIMM memory;
- baseboard IDE IDENTIFY geometry and DMA service;
- OHCI re-enumeration for the QC/SC USB devices;
- SMC AV-pack/tray behavior for a machine without a DVD drive;
- the FS454 SMBus device and EEPROM generation;
- the Chihiro JVS, card, drive-board and netboard devices.

A `.bin` image selects Chihiro for that launch; the shell also writes
`default_machine = 'chihiro'` when **Enable Chihiro** is on.

### Windows presentation

`0011` and `0015` fix two host-side presentation problems: the DXGI presenter no
longer calls GL after the context is destroyed, and the WGL interop attachment
uses a renderbuffer that keeps NVIDIA's native flip presentation active. These
do not change emulation, but they prevent exits/crashes and a slow copy path on
Windows.

### Vulkan device selection

Upstream xemu 0.8.140 chooses the Vulkan physical device by matching the OpenGL
display device UUID, with `display.vulkan.force_physical_device` as an override.
XGrid's Vulkan path is GL-free: the core owns the window, the Vulkan presenter
uses the renderer's selected device, and no GL context exists to provide a
display UUID. XGrid keeps the name-based
`display.vulkan.preferred_physical_device` override instead and exposes it as
**Settings → Graphics → Preferred Vulkan GPU**. This is an intentional
divergence, not a missing port.

## Existing upstream files changed

The following table is the complete source/build file list for the comparison,
with the feature that owns the change. Some files are listed more than once
because they carry more than one feature.

| File | Change |
| --- | --- |
| `.gitignore` | Keep the patch record tracked and ignore generated Meson wrap-hash sidecars. |
| `audio/audio.c` | Register the WASAPI driver in the per-direction option factory. |
| `audio/audio_template.h` | Map the WASAPI device to its per-direction options. |
| `audio/dsoundaudio.c` | Parse a DirectSound device GUID and pass it to `IDirectSound_Initialize`. |
| `audio/meson.build` | Build `wasapiaudio.c` when WASAPI is available. |
| `block/meson.build` | Build `blkmemory.c` into the system sources. |
| `block/snapshot.c` | Skip non-snapshot-capable devices in the all-device path; keep the strict check for explicit lists. |
| `build.sh` | Keep the MinGW system libraries on the link line instead of in `CFLAGS`, so the Windows ARM64 build does not treat them as unused compile arguments. |
| `config_spec.yml` | Add `general.shader_cache_dir`, `display.quality` FXAA/downsampling/anisotropy and shader preset path/parameters, `display.color`, `display.geometry` signed overscan and per-edge crops, `sys.default_machine`/`last_machine`, the full `chihiro.*` schema and `chihiro.roms.disc_key_path`. |
| `hw/ide/core.c` | Chihiro baseboard IDENTIFY geometry, DIMM capacity and DMA service hook. |
| `hw/usb/hcd-ohci.c` | Chihiro USB enumeration/re-enumeration hooks and port behavior. |
| `hw/xbox/meson.build` | Build the `chihiro` subdirectory. |
| `hw/xbox/xid-gamepad.c` | Add the steering-wheel, light-gun and Steel Battalion XID devices, descriptors and report sizes. |
| `hw/xbox/xid.c` | Route controller reports through the XID builders; add SBC packed input decode and pointer aim/overlay for light guns and the SBC. |
| `hw/xbox/xid.h` | Define the new XID device types and the multi-kind report/capability state. |
| `hw/xbox/mcpx/apu/monitor.c` | Feed the mixed APU frame buffer to the core recorder. |
| `hw/xbox/nv2a/nv2a.c` | Renderer `post_load` hook; Chihiro shader-cache game-name hook (currently a no-op). |
| `hw/xbox/nv2a/nv2a.h` | Declares the hooks above. |
| `hw/xbox/nv2a/pgraph/gl/display.c` | Black out rows below the guest surface and clamp presentation edge sampling. |
| `hw/xbox/nv2a/pgraph/gl/texture.c` | Upload texture rows at byte alignment for narrow 1 BPP formats; create replacement RGBA8 texture bindings with identity swizzle and pack mip chains. |
| `hw/xbox/nv2a/pgraph/vk/texture.c` | Use pack hashes in the texture key and upload replacement RGBA8 images/mip chains with identity view swizzle. |
| `hw/xbox/nv2a/pgraph/vk/shaders.c` | Skip original format component swizzles for overridden texture stages. |
| `hw/xbox/nv2a/pgraph/vk/renderer.h` | Add the pack hash to `TextureKey` and the replacement image pointer to `TextureBinding`. |
| `hw/xbox/nv2a/pgraph/meson.build` | Build the NV2A texture-pack identity helper into PGRAPH. |
| `hw/xbox/nv2a/pgraph/glsl/psh.c` | Use the orientation-corrected point-sprite coordinate. |
| `hw/xbox/nv2a/pgraph/glsl/psh.h` | Emit a vertically flipped `gl_PointCoord` for point sprites. |
| `hw/xbox/nv2a/pgraph/glsl/vsh.c` | Apply the resolution scale at the shared `gl_PointSize` assignment. |
| `hw/xbox/nv2a/pgraph/glsl/vsh-ff.c` | Leave fixed-function `oPts` at native scale for the shared assignment. |
| `hw/xbox/nv2a/pgraph/pgraph.c` | Route point-size writes through the begin/end check; claim the framebuffer and wait for the display loop before parking the CPU for a renderer switch. |
| `hw/xbox/nv2a/pgraph/pgraph.h` | Add the `post_load` renderer operation and `pgraph_set_point_size`; track the framebuffer claim and the `REQUESTED` switch phase. |
| `hw/xbox/nv2a/pgraph/vertex.c` | Convert inline UB_D3D attributes from BGRA to RGBA. |
| `hw/xbox/smbus_xbox_smc.c` | Chihiro AV pack, tray state and QuickReboot scratch handling. |
| `hw/xbox/xbox.c` | Add the `chihiro` machine property, media/base boards, DIMM image load (including direct source mount), FS454, QC/SC USB and save flush. |
| `hw/xbox/xbox.h` | Add the Chihiro machine flag. |
| `include/system/cpu-timers.h` | Declare the virtual-clock scale. |
| `Makefile` | Read Meson build options from the configured build directory. |
| `meson.build` | Add `xgrid-core`, `xgrid_vulkan`, and WASAPI detection and priority. |
| `meson_options.txt` | Add `xgrid_vulkan` (off by default) and the `wasapi` feature. |
| `qapi/audio.json` | Add the DirectSound `device` string option and the WASAPI device/exclusive/latency options. |
| `scripts/xemu-version.sh` | Use a POSIX shell and a POSIX version test so a Windows host cannot resolve `bash` to the WSL stub. |
| `system/cpus.c` | Apply the virtual-clock scale. |
| `system/vl.c` | Select Xbox/Chihiro, choose Chihiro firmware/EEPROM, skip the HDD/DVD for Chihiro and select XGrid disc drivers. |
| `ui/meson.build` | Link CoreFoundation/IOKit on macOS for Chihiro pointer input. |
| `ui/xemu-input.c` | Add the shell pad sink, the Chihiro JVS/gun/card/force-feedback input path, the new XID controller drivers and the core-window pointer query for light-gun/SBC aim. |
| `ui/xemu-input.h` | Declare the new input hooks, driver names and pointer query. |
| `ui/xemu-notifications.h` | Add a warning notification entry point. |
| `ui/xemu-settings.cc` | Add Chihiro machine detection/settings and media probing. |
| `ui/xemu-settings.h` | Declare the Chihiro helpers. |
| `ui/xemu-snapshots.c` | Open the dedicated snapshot store and read its metadata instead of the HDD. |
| `ui/xemu-snapshots.h` | Declare the core-side screenshot request. |
| `ui/xemu.c` | Add the audio probe, fast-forward, the display sink, the standalone run split and string runtime-setting launch/TOML loading for shader presets. |
| `ui/xemu-present.cc` | The presentation filter shader, colour/geometry uniforms, the GP readback ring and the screenshot/thumbnail readback, extracted from the removed UI subtree. |
| `ui/xemu-vk-present.cc` | Vulkan presentation sink: swapchain/present modes, HDR output, core overlays, capture/readback rings, presentation filters and the optional librashader shader-preset chain. |
| `ui/win32-dxgi-present.cc` | Exit cleanup, WGL/DXGI interop presentation fixes and a no-adapter headless fallback. |

### Build and dependency changes

- The tracked tree adds `GNUmakefile`, `XEMU_VERSION`, `XEMU_COMMIT`,
  `XEMU_REVIEWED_COMMIT`, `dependencies.json`, `msys2-packages.lock` and the
  solution anchor `XGrid.Xemu.Tree.csproj`.
- Vulkan is gated by `xgrid_vulkan` (default off) instead of always probed. The
  Windows release build script turns it on; a Linux build only gets Vulkan when
  the build passes `-Dxgrid_vulkan=true` and the dependencies are present.
- The `dsp56300` downloader verifies the release archive SHA-256 for the host
  target before unpacking it.
- Windows ARM64 keeps the compatibility reporter out of that build. `0028` also
  keeps the MinGW system libraries on the link line so clang does not reject
  them as unused compile arguments. The `0029` CRT `setjmp` workaround is now
  the plain upstream definition because the in-process shim is gone.
- `.gitignore` keeps `xemu-patches/*.patch` tracked and ignores Meson wrap-hash
  sidecars.
- The Rust dependency wraps present in the pristine 0.8.139 subproject set are
  not used by this build; Vulkan subprojects are fetched on demand.

## What did not change

- The Xbox machine, QEMU TCG CPU, MCPX/APU/ACI, USB/OHCI and SMBus remain the
  upstream implementation except for the Chihiro hooks, the XID controller
  types (`0252`), the cold-boot RAM pattern (`0183`), the Pentium III SSE
  reciprocal/rsqrt approximation
  (`0233`; tables from Bochs, model in `xgrid-core/cpu/`), the optional CPU
  clock instruction budget (`0259`), the IDE/ATAPI DVD
  authentication and challenge commands (`0182`, `0184`), the PVIDEO overlay 1,
  PVIDEO `SIZE_IN` reset, vertex-shader exceptional-value work and NV2A
  clip/depth/CLAMP_OGL updates (`0187`, `0188`, `0189`, `0190`) listed above.
- The OpenGL and Vulkan renderers keep their upstream rendering paths. Vulkan is
  an additional backend, not a replacement.
- The xemu 0.8.140 GL `release_surface_texture` change is not ported: XGrid's
  framebuffer mailbox claims the framebuffer before surface acquisition, so the
  release remains required when the temporary texture is deleted.
- The xemu 0.8.140 Vulkan display-UUID selection is not ported; see the Vulkan
  device selection note above.
- The xemu 0.8.141 Vulkan logic-op feature is enabled only when the device
  supports it, matching XGrid's optional `geometryShader` handling for
  MoltenVK. A device without logic ops keeps the previous blend pipeline
  instead of failing device creation.
- The xemu 0.8.141 FreeBSD build support, CI workflow updates, cross-toolchain
  Dockerfile changes and the FreeBSD-only `dsp56300` source-build fallback are
  not ported: XGrid targets Windows, Linux and macOS, keeps its own CI, and
  pins verified `dsp56300` 1.0.0 release archives.
- The XBE, XDVDFS and FATX readers are unchanged; the upstream VM-state
  serializer is unchanged, while XGrid wraps the snapshot stream in its
  versioned container (`0260`).
- The standalone `XGridCore.exe` still exists and still uses the upstream UI. The
  XGrid shell launches it as a separate process; it does not reimplement the
  Xbox.
- Game compatibility is inherited from xemu 0.8.139, plus the media drivers,
  Chihiro support and the selected upstream fixes through xemu 0.8.141
  documented in [Compatibility](compatibility.md).

## Rebuilding and checking the comparison

Build the tracked core:

```powershell
pwsh -File scripts/build-native-xemu.ps1
```

Check the core baseline:

```powershell
pwsh -File scripts/core-baseline.ps1
```

Compare a file against the pristine baseline without changing either tree:

```powershell
git diff --no-index -- References2/xemu-0.8.139/hw/xbox/xbox.c core/hw/xbox/xbox.c
```

The pristine tree is an oracle, not a working copy. The current upstream
revision, dependency locks and weekly report are described in
[Core lineage and upstream](../development/xemu-upstream.md).

## Related pages

- [Architecture](architecture.md) — shell/core split and the command contract.
- [The native core](../development/core.md) — build and extension rules.
- [Compatibility](compatibility.md) — supported surface and limitations.
- [Licensing](../legal/licensing.md) — GPL, LGPL and BSD notices.
- [Core lineage and upstream](../development/xemu-upstream.md) — lineage,
  upstream reference and dependency locks.
