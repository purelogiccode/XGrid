# FixCore — Core Performance Audit and Work Plan

Legend:

- `[ ]` To investigate / fix / benchmark
- `[x]` Already verified as done or confirmed as a non-issue (do not regress)

Goal: maximum emulator performance across CPU, GPU, startup, frame pacing, media and recording. Work through one item at a time, measure before and after, and commit each logical fix separately.

## Rules for every fix

- [x] Establish a focused measurement before changing code.
- [x] Keep hot paths allocation-free and avoid adding per-frame copies.
- [x] Pin behavior with a regression/unit test where practical.
- [x] Run `scripts/core-benchmark.ps1` before/after for core changes.
- [x] Check the core stats overlay metrics: guest frame time p50/p95/p99/1% low, present lateness, `last_stall_time`, pipeline/shader cache hits/misses, queue submit waits, VRAM/memory usage.
- [x] Run required gates: solution build/tests, `dotnet format`, `jb inspectcode`, native build/tests, `scripts/native-test.ps1`, provenance/host/port checks.
- [x] Update docs/wiki and patch records only when behavior, settings, or upstream files change.
- [x] Keep one logical change per commit; push `--all` and `--tags`; `scripts/git-audit.ps1` must report `CLEAN`.

---

# P0 — Highest-impact stalls

## P0-1 Vulkan `FLIP_STALL` waits for the GPU every frame

- [x] Remove the synchronous host fence wait from the normal Vulkan flip-stall/frame-boundary path.
- Result:
  - `FLIP_STALL` now uses the deferred command-buffer fence path; the fence is reaped when the command buffer is reused instead of blocking the guest/PFIFO thread at every flip.
  - ZPASS reports poll the deferred fence with `vkGetFenceStatus()` instead of blocking, with `pgraph_vk_wait_command_buffer()` used only once the fence has signaled.
  - Validated with OpenGL benchmark gate (`PASS`), Vulkan benchmark runs, still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical), and Vulkan snapshot render check (`PASS`, byte-identical).
  - Patch record: `core/xemu-patches/0201-nv2a-vk-async-flip-stall.patch`.
- Evidence:
  - `core/hw/xbox/nv2a/pgraph/pgraph.c:1136-1143` runs `NV097_FLIP_STALL` from the guest frame path.
  - `core/hw/xbox/nv2a/pgraph/vk/renderer.c:143-147` calls `pgraph_vk_finish(VK_FINISH_REASON_FLIP_STALL)`.
  - `core/hw/xbox/nv2a/pgraph/vk/draw.c:2845-2942` waits the previous deferred submit and then calls `vkWaitForFences(..., UINT64_MAX)` at `2935` for every non-`PRESENTING` finish while `pgraph.lock` is held.
  - OpenGL only issues `glFlush()` on the equivalent path (`core/hw/xbox/nv2a/pgraph/gl/renderer.c:128-140`).
- Fix direction:
  - Keep the frame-end submit asynchronous.
  - Use multiple command buffers/fences in flight or defer waits until the command buffer/resources are actually reused.
  - Avoid holding `pgraph.lock` across any eventual wait.
- Acceptance:
  - No `vkWaitForFences(..., UINT64_MAX)` on every guest flip.
  - Improved p99 / 1% low and reduced render-thread stall time.
  - Same visual output and frame timing under benchmark and still-scene checks.

## P0-2 Vulkan auxiliary submissions drain the whole queue with `vkQueueWaitIdle`

- [x] Replace single-time command `vkQueueSubmit` + `vkQueueWaitIdle` with batched recording or a fenced async ring.
- Result:
  - Single-time uploads now submit through an 8-slot auxiliary command-buffer ring with per-slot fences. Submission no longer waits for the whole queue or holds `xemu_vk_queue_lock` during device work.
  - Slot reuse first polls its fence and only waits when the ring is full; texture, surface, PVIDEO and dummy uploads overlap GPU execution and reuse non-overlapping slices of the staging source arena, resetting the arena only after retiring in-flight upload fences.
  - Surface downloads and display-pixel readbacks wait only for their own auxiliary submit fence before the host reads staging memory. The main command-buffer staging sync keeps a dedicated command buffer, and finalization drains the main and auxiliary fences before destroying resources.
  - Remaining `vkQueueWaitIdle` use is the one-time GPU-properties probe at renderer initialization.
  - Validated with Vulkan benchmark runs (baseline median 154.6 fps, 76.0 ms p99; post-change fresh-cache runs 155-159 fps with p99 60.6-67.6 ms, with host-load noise in first-frame timing), OpenGL/Vulkan still-scene render parity (`PASS`, byte-identical), and Vulkan snapshot render check (`PASS`, byte-identical).
  - Patch record: `core/xemu-patches/0202-nv2a-vk-async-aux-submissions.patch`.
- Evidence:
  - `core/hw/xbox/nv2a/pgraph/vk/command.c:90-110` submits `aux_command_buffer` and calls `vkQueueWaitIdle(r->queue)` at line 106 while holding `xemu_vk_queue_lock`.
  - The same queue lock is used by the presenter (`core/ui/xemu-vk-present.cc:1095-1098`, `3167-3169`, `3198-3200`, `3412-3414`), so render-thread uploads block presentation too.
  - Call sites:
    - texture uploads: `vk/texture.c:556`, `1005`
    - surface download/create/upload: `vk/surface.c:221`, `847`, `1048`
    - PVIDEO overlay: `vk/display.c:168`, `1348`
    - other single-time cleanup/handoff: `vk/draw.c:2872`
- Fix direction:
  - Record uploads/downloads into the active frame command buffer where legal.
  - Or use a ring of auxiliary command buffers/staging buffers with per-submit fences instead of `vkQueueWaitIdle`.
  - Consider a dedicated transfer queue where supported.
  - Track image layouts to remove redundant transitions.
- Acceptance:
  - No `vkQueueWaitIdle` on per-frame/per-upload hot paths.
  - Render thread and presenter no longer block behind full-queue drains.
  - No validation errors; still-scene/render parity passes.

## P0-3 Vulkan presenter blocks after `vkQueuePresentKHR`

- [x] Eliminate the per-frame presenter CPU wait after present, or move it so it overlaps pacing/CPU work safely.
- Result:
  - `xemu_vk_present_frame()` now waits the previous filter-pass fence at the start of the frame, before touching the display view, descriptor sets, parameter buffer, command buffer or overlay resources.
  - Removed the `vkWaitForFences(..., UINT64_MAX)` immediately after `vkQueuePresentKHR`; the call returns right after queuing presentation so the host pacing delay overlaps GPU filter/presentation work.
  - Fence reset now happens only immediately before `vkQueueSubmit`, so early returns on swapchain acquire/present out-of-date paths leave the fence signaled for the next frame.
  - Validated with still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical), Vulkan snapshot render check (`PASS`, byte-identical), and Vulkan benchmark runs under heavy concurrent host load (median 122.3 -> 135.0 fps, p99 255.4 -> 171.4 ms, 1% low 4 -> 6 fps).
  - `core/ui/xemu-vk-present.cc` is XGrid-native (not in the upstream baseline), so no upstream patch record is added.
- Evidence:
  - `core/ui/xemu-vk-present.cc:3104` waits the previous fence before reusing presenter resources; descriptor writes occur before that wait.
  - `core/ui/xemu-vk-present.cc:3216` waits `p.fence` with `UINT64_MAX` immediately after `vkQueuePresentKHR`.
  - The end-of-frame wait is relying on preventing descriptor updates from racing the previous frame.
- Fix direction:
  - Move the fence wait to the start of the next `xemu_vk_present_frame()` before any descriptor update.
  - Or double-buffer presenter descriptor sets/command buffers so the CPU can proceed without waiting for the prior filter pass.
  - Make descriptor reuse safe without serializing presentation.
- Acceptance:
  - CPU does not wait for GPU filter completion at the end of every `xemu_vk_present_frame()`.
  - Frame pacing delay overlaps GPU work.
  - No descriptor-in-use validation errors; visual output unchanged.

## P0-4 Vulkan display handoff host waits

- [x] Remove or overlap per-frame display fence and previous render-submit waits.
- Result:
  - Replaced the single Vulkan display command buffer/fence/descriptor set with a 4-slot ring. Slot reuse polls its fence and only waits that slot when it is still busy, while descriptor sets and command buffers stay tied to the slot.
  - Enabled Vulkan 1.2 `timelineSemaphore` when available. Display submissions signal a monotonic timeline value after the display pass, and the frame description (version 3) publishes that semaphore/value; the presenter waits the value in its filter/readback submit on the GPU instead of blocking the host on the display fence.
  - Removed the per-frame renderer display-fence wait from `pgraph_vk_render_display()` and command recording. Display-image layout is tracked across frames, and rare resize/recreation, VGA fallback and teardown still drain the display slots and device safely.
  - Presenter screenshot, capture and headless readback submissions now wait the frame-ready timeline value instead of host-waiting the display fence, then wait only their own readback fence where CPU consumption requires it. The display-fence host wait remains only as a fallback when timeline semaphores are unavailable.
  - Validated with still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical), Vulkan snapshot render check (`PASS`, byte-identical), and Vulkan benchmark runs under heavy host load (P0-3 median 135.0 fps / 171.4 ms p99; P0-4 runs 108-160 fps with p99 75.8-140.9 ms across samples).
  - Native build/tests (8/8), C# build/tests (all green), `dotnet format`, InspectCode gate and provenance/host-include/port checks passed.
  - Patch record: `core/xemu-patches/0203-nv2a-vk-display-timeline-handoff.patch`.
- Evidence:
  - `core/hw/xbox/nv2a/pgraph/vk/display.c:799-809` performs `vkWaitForFences(..., UINT64_MAX)` for the previous display fence.
  - It is called from `vk/display.c:1110` and defensively from `begin_display_commands()` at `816`.
  - `vk/display.c:835-865` makes the renderer display submit wait on presenter completion semaphores; combined with the host display fence wait, presenter pacing stalls the render thread.
  - `vk/draw.c:2826` / `3023` waits the previous deferred `PRESENTING` submit fence at the start of the next pre-draw.
- Fix direction:
  - Double-buffer display images/command buffers and use timeline semaphores or per-slot fences.
  - Avoid waiting on the previous display pass before starting the next renderer frame whenever the target image is not being overwritten.
  - Keep resource lifetime tied to command-buffer slots.
- Acceptance:
  - No full-device/queue fence wait on the normal display handoff path.
  - Reduced render-thread stall and present lateness.
  - Still-scene parity passes; no image corruption or validation errors.

## P0-5 Vulkan eagerly reserves ~4.7 GiB of buffers

- [x] Replace eager fixed multi-hundred-MiB allocations with lazy/growable buffers sized to actual use.
- Result:
  - All Vulkan storage buffers start unallocated. Host-visible buffers are mapped once on creation; every buffer grows geometrically (1.5x) from a small per-buffer initial size to the observed high-water mark. Paired staging/destination buffers grow together, and growth drains only the command/auxiliary submissions that can reference the old allocation.
  - `BUFFER_COMPUTE_SRC`/`DST` are allocated only when a depth/stencil compute path or zeta-to-texture copy actually needs them, sized to the current surface. The eager 2 x 800 MiB reservations are gone.
  - The vertex RAM mirror is allocated and copied from VRAM on first 3D vertex use instead of at renderer init; VGA/2D startup never pays for it. The full-VRAM flush path only refreshes it when it has been initialized.
  - Host staging uploads/downloads use persistent mappings, and the auxiliary upload ring grows on demand without per-call map/unmap overhead.
  - Whole-allocation flush/invalidate was replaced: staging downloads invalidate only the used range, and vertex RAM host writes are tracked by page bitmap and flushed/synchronized only for written ranges instead of `VMA_WHOLE_SIZE` over the full allocation on every submit.
  - Measured on the fixed 900-guest-frame Vulkan scene under the same host load: core peak private memory dropped from 7084.6 MiB to 2398.0 MiB; peak GPU dedicated memory dropped from 3262.2 MiB to 183.1 MiB; peak GPU shared memory dropped from 1702.4 MiB to 96.6 MiB; first-frame time dropped from 2.14 s to 1.07 s (single measurement).
  - Validated with still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical) and Vulkan snapshot render check (`PASS`, byte-identical); 3-run Vulkan benchmark after the change recorded 137.3/139.2/153.4 fps, with first-frame times 1.28/0.93/1.05 s under variable host load. Final measurement after the staging rebuild showed 2397.7 MiB private / 183.1 MiB GPU dedicated / 96.6 MiB GPU shared and 1.17 s first-frame time.
  - Native build/tests (8/8), C# build/tests, `dotnet format`, InspectCode gate and provenance/host-include/port checks passed.
  - Patch record: `core/xemu-patches/0204-nv2a-vk-lazy-growing-buffers.patch`.
- Evidence:
  - `core/hw/xbox/nv2a/pgraph/vk/buffer.c:63-157` creates all persistent storage buffers at init:
    - staging SRC/DST: 2 x 64 MiB host-mapped
    - compute SRC/DST: 2 x 800 MiB device
    - index/index staging: 2 x ~200 MiB
    - vertex inline / staging: 2 x ~1.28 GiB (one device, one host-mapped)
    - vertex RAM: roughly VRAM-sized host-mapped
    - uniform/staging: 2 x 8 MiB
  - Total is roughly 4.7 GiB of reservations before rendering.
  - Large uploads flush/invalidate whole allocations with `VMA_WHOLE_SIZE` (`vk/display.c:159-161`, `vk/texture.c:548-550`, `vk/surface.c:473-475`, `1045-1046`).
  - Agent audit specifically flags the compute/vertex-inline pools and whole-size flushes as VRAM/OOM and startup risks.
- Fix direction:
  - Allocate compute conversion buffers only when the depth/stencil compute path is used.
  - Grow vertex-inline and staging arenas from small initial sizes to observed high-water marks.
  - Share/recycle host staging buffers as a ring.
  - Flush/invalidate only the used range.
  - Verify with VMA budget stats and real GPU memory tools.
- Acceptance:
  - Baseline rendered scene works with substantially lower startup memory.
  - 4–8 GiB GPU systems do not hit allocation failures or VRAM thrashing.
  - First-frame time and steady-state memory improve or remain equal.

## P0-6 Huge eager shader/resource pools

- [x] Bound, lazy-allocate, or remove the 50k-entry shader/LRU pools and 51,200 GL buffer objects at startup.
- Result:
  - Added an optional `grow` callback to `Lru`; when no free node is available the cache grows geometrically until its configurable entry cap (`XGRID_SHADER_CACHE_MAX_ENTRIES`, default 50k) and only then evicts the least-recently-used entry. Nodes are allocated in chunks and freed at finalize.
  - OpenGL shader bindings start at 256 entries, OpenGL shader modules start at 256 entries, and Vulkan shader modules start at 512 entries instead of all three caches allocating 50,000 entries eagerly.
  - The OpenGL element cache starts at 512 entries and creates GL buffer objects only in growth chunks (up to 2048 per chunk), reusing the buffer object when an entry is reused; startup no longer calls `glGenBuffers` for 51,200 buffers.
  - Added an LRU growth/eviction unit test in `test-xgrid-pgraph`; verified the cache grows before evicting, stops at its cap, and reuses the evicted node.
  - Measured on the fixed 900-guest-frame scene under the same host load: OpenGL core peak private memory dropped from 2563.6 MiB to 2301.9 MiB, peak working set from 736.2 MiB to 459.6 MiB, and first-frame time from 1.77 s to 1.62 s (single measurement; FPS noise within host-load variation). Vulkan peak private memory dropped from 2397.7 MiB to 2280.0 MiB and peak working set from 640.2 MiB to 390.3 MiB; 3-run Vulkan benchmarks recorded 151.6/160.8/161.1 fps with p99 69.1/68.4/65.5 ms.
  - Native build/tests (including the new LRU growth/eviction test), C# build/tests, `dotnet format`, InspectCode gate and provenance/host-include/port checks passed.
  - Patch record: `core/xemu-patches/0205-nv2a-lazy-lru-cache-pools.patch`.
- Evidence:
  - OpenGL allocates 50,000 `ShaderBinding` entries and 50,000 `ShaderModuleCacheEntry` entries at startup (`core/hw/xbox/nv2a/pgraph/gl/shaders.c:613-636`). Each carries large shader-state keys.
  - OpenGL calls `glGenBuffers` for 51,200 element-cache buffers at startup (`gl/vertex.c:258-272`).
  - Vulkan allocates 50,000 `ShaderModuleCacheEntry` entries eagerly (`vk/shaders.c:535-544`).
- Fix direction:
  - Start with small fixed caches and grow geometrically to a configurable upper bound.
  - Reduce cache key size where possible.
  - Create GL buffer objects from a smaller free pool, growing on demand.
  - Measure startup time, working set, commit charge and driver memory.
- Acceptance:
  - Startup shader/resource memory drops drastically.
  - Shader-heavy workloads still hit cache with acceptable LRU limits.
  - First-frame/startup time improves without runtime hitches.

## P0-7 PVIDEO overlay conversion and upload every frame

- [x] Add dirty tracking and reusable conversion buffers; merge Vulkan upload into display command buffer.
- Result:
  - Added `DIRTY_MEMORY_PVIDEO` as a dedicated VRAM dirty-logging client so CPU/TCG writes and PGRAPH surface downloads/blits mark overlay pages without consuming the NV2A/NV2A_TEX dirty bits. PVIDEO rendering consumes and clears only its own bits.
  - Added a shared per-overlay upload cache keyed by source base/limit/offset, pitch/format, input dimensions and color key. Unchanged overlays with clean VRAM pages skip both conversion and GPU upload; changed metadata forces a refresh. Overlapping overlay ranges are handled conservatively.
  - OpenGL now reuses a growable persistent RGBA conversion scratch buffer instead of allocating and freeing a full frame every display pass; unchanged static overlays skip conversion and `glTexImage2D` entirely.
  - Vulkan uses the same dirty/metadata skip path, reuses its persistent staging arena and asynchronous auxiliary ring for changed frames (no per-frame heap allocation or queue drain), and updates the cache only after a successful upload. The upload remains in the auxiliary ring rather than the display command buffer because the ring avoids sharing a single pvideo image across in-flight display slots.
  - Added a unit test for the upload-cache key/metadata matching. Validated with `test-xgrid-pvideo` (4/4), still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical), Vulkan snapshot render check (`PASS`, byte-identical), and native Vulkan benchmark runs under host load.
  - Native build/tests (29/29 unit including PVIDEO, 8/8 Xbox), C# build/tests, `dotnet format`, InspectCode gate and provenance/host-include/port checks passed.
  - Patch record: `core/xemu-patches/0206-pvideo-overlay-dirty-upload-cache.patch`.
- Evidence:
  - OpenGL `vk/...` equivalent: `core/hw/xbox/nv2a/pgraph/gl/display.c:192-271` allocates `width * height * 4` per frame, converts YUY2 pixel-by-pixel, uploads with `glTexImage2D`, frees every frame.
  - Vulkan `core/hw/xbox/nv2a/pgraph/vk/display.c:137-207` maps staging, converts, submits single-time command buffer and waits idle every frame when enabled; comment notes missing dirty tracking.
- Fix direction:
  - Reuse a persistent conversion scratch buffer.
  - Track overlay base/offset/stride/dimensions/color-key and VRAM dirty pages; skip upload when unchanged.
  - Record upload in the display command buffer.
  - Consider GPU shader conversion if CPU conversion remains hot.
- Acceptance:
  - Static overlays upload once, not every frame.
  - Video overlays avoid per-frame heap allocation/queue drain.
  - Overlay visual parity and compositing behavior unchanged.

## P0-8 Vulkan VGA/2D fallback conversion under `pgraph.lock`

- [x] Eliminate full-frame CPU allocation/conversion and lock scope on VGA/2D presentation.
- Result:
  - Added `xgrid_frame_convert_rgba8_to()` with row-wise 32-bit word conversion into a caller-provided buffer; `xgrid_frame_copy_rgba8()` now uses the same path. Multi-line VGA conversion unit coverage was added for the reusable destination.
  - Added VGA surface update generation tracking in the display listener (`dpy_gfx_update` and surface switches) so the core knows when a VGA frame is unchanged; unchanged frames reuse the renderer's cached display frame without conversion or GPU copy.
  - Split the Vulkan VGA present into `begin`/`end` phases. `begin` acquires one display slot (instead of draining every display slot with `wait_display_slots`) and returns a persistent, mapped, host-coherent staging buffer owned by that slot. `nv2a_present_vga_frame()` drops `pgraph.lock` while converting directly into that buffer, then reacquires it only to record/submit the copy and publish the mailbox frame.
  - Staging buffers are allocated lazily once per display slot and reused; removed per-frame `vkMapMemory`/`vkUnmapMemory` and the full-frame `g_malloc`/conversion buffer. The 3D display path invalidates the VGA frame cache when it writes the shared display image.
  - Validated with frame-conversion unit tests (7/7), still-scene OpenGL/Vulkan render parity (`PASS`, byte-identical), Vulkan snapshot render check (`PASS`, byte-identical), and dashboard VGA fallback captures; the dashboard animates between runs (the VGA path was active in the Vulkan log), so byte-for-byte dashboard comparison is not a stable anchor.
  - Native build/tests (29/29 unit, 8/8 Xbox), C# build/tests, `dotnet format`, InspectCode gate and provenance/host-include/port checks passed.
  - Patch record: `core/xemu-patches/0207-pvideo-vga-async-locked-conversion.patch`.
- Evidence:
  - `core/hw/xbox/nv2a/pgraph/vk/display.c:1157-1308` waits previous display fence, calls `xgrid_frame_copy_rgba8()` (full-frame allocation + scalar conversion), maps staging and copies full frame, submits display command buffer.
  - Caller holds `pgraph.lock` across present (`core/hw/xbox/nv2a/pgraph/pgraph.c:542-552`).
  - `core/xgrid-core/display/xgrid-frame.c:12-79` performs scalar per-pixel RGBA conversion.
- Fix direction:
  - Reuse surface-conversion buffers.
  - Add dirty/change tracking for the VGA framebuffer.
  - Use row/SIMD conversion; avoid allocating per frame.
  - Narrow or remove lock scope around CPU conversion and submit.
- Acceptance:
  - Boot/dashboard/2D scenes do not allocate full-frame buffers every frame.
  - Guest PGRAPH MMIO is not blocked for conversion/copy duration.
  - VGA output visual parity passes.

## P0-9 Unlimited presentation can spin on duplicate frames

- [x] Stop presenting unchanged frames in a tight loop for `Unlimited` and unresolved-refresh cases.
- Result:
  - Added NV2A display-update, renderer-state and guest-flip generations with a condition wait (`nv2a_wait_for_display_update`) and a non-rendering active-3D-surface query (`nv2a_has_framebuffer_surface`). The render loop now presents only for new guest flips, VGA/2D dirty generations, renderer state flushes/switches, or forced requests (screenshot, frame hash, recording due, overlay/speed badge refresh, live setting revision). Pure VGA-mode flips are consumed without re-presenting unchanged 2D output, and VGA dirty notifications coinciding with an active 3D surface are skipped.
  - Normal window and pixel-sink runs wait on the update generation when idle (16 ms housekeeping timeout, 2 ms while recording) instead of spinning `gl_render_frame`. A low-rate 4 Hz probe covers still 3D scenes that draw without submitting a flip until the first flip arrives. Idle-and-rendering GL present fences are reaped in the loop so the frame mailbox is released without waiting for a new guest frame.
  - The `counters-only` headless benchmark sink intentionally keeps the historical continuous presentation pace so `--frames` and presented-frame throughput benchmarks remain available and unchanged.
  - Auto frame-limit resolution now falls back to `XGRID_FRAME_LIMIT_FALLBACK` (60 fps) when the display refresh is unknown or invalid instead of resolving to unlimited; unit tests and user/reference docs and wiki were updated.
  - OpenGL VGA fallback keeps a per-console texture cached by surface pointer, geometry, format and data pointer and uploads only when the VGA dirty generation changes, instead of creating, uploading and deleting a texture every frame. `xgrid_settings_revision()` tracks live presentation setting changes so commands re-present static screens.
  - Follow-up fix: the GL and Vulkan fallback framebuffer paths now acquire the published frame from the mailbox, so its display fence stays owned until the presenter releases it; handing out the renderer's current fence directly let the next publish delete it while the presenter waited (`GL_INVALID_VALUE` from `glWaitSync`). Patch record `0209-presentation-frame-mailbox-ownership.patch`.
  - Patch record: `core/xemu-patches/0208-presentation-update-gating.patch`.
- Evidence:
  - Normal hidden-window dashboard paused under `Unlimited` with the full pixel sink over 3 s: P0-8 baseline `OPENGL` 867.7 presented fps / 164.6% process CPU (4.953 CPU-s), `VULKAN` 69.6 fps / 88.0% CPU (2.641 CPU-s); P0-9 `OPENGL` 0 presented frames / 4.7-5.2% CPU (0.141-0.156 CPU-s), `VULKAN` 0 presented / 0.5-3.1% CPU (0.016-0.094 CPU-s) across repeated runs.
  - Active dashboard over 2 s: `OPENGL` 59.8 presented fps and `VULKAN` 59.8 fps, matching the guest's 60 Hz flips; paused measurement immediately returns to 0 presented frames. `Auto` (-1, 165 Hz host) active was 59.8 fps and paused 0 frames.
  - `scripts/render-parity-check.ps1 -SkipAnchors -SkipSnapshot` passed byte-identical (`EC7517F2...`); `scripts/snapshot-render-check.ps1 -Renderer OPENGL` and `-Renderer VULKAN` left the picture byte-identical; the animated dashboard capture (`frame-parity-check.ps1 -GuestFrames 600 -SkipAnchors`) still differs by animation phase between runs (equal channel means), so it remains a non-deterministic scene rather than an anchor.
  - `scripts/core-benchmark.ps1 -GuestFrames 900 -Runs 1` passed the GuestFrames gate against `benchmarks/core-benchmark/win-x64.json` (`onePercentLowFps` 16 -> 17, p50 31.26 -> 25.78 ms, p99 61.12 -> 60.47 ms, `RESULT: PASS`).
  - Native build/tests (29/29 unit, 8/8 Xbox), C# build/tests, `dotnet format`, InspectCode gate, and provenance/host-include/port checks passed.

## P0-10 OpenGL shader compile/cache/thread churn

- [x] Move OpenGL compile/cache work off the render thread where possible and replace per-shader threads with one bounded worker.
- Result:
  - Added `xgrid-core/gl/xgrid-shader-cache.c/.h` to serialize, parse and validate OpenGL shader cache records with bounded metadata/program limits. Oversized, truncated, mismatched or trailing-data records are rejected before allocation; a budget-limited record returns a distinct too-large result so a valid large entry is skipped rather than unlinked. Added `test-xgrid-shader-cache` (roundtrip, policy/version/state mismatch, corrupt lengths, truncation and trailing bytes).
  - Replaced the per-shader `QemuThread` cache writers with one bounded shader worker that owns both background preload and cache writes. Preload is capped at 512 records / 64 MiB and the cache-write queue at 128 jobs / 64 MiB; dropped writes are freed immediately. The reload list is written most-recently-used first.
  - Added a shared OpenGL context for the shader worker (`g_nv2a_context_shader`). Cached program binaries are parsed, validated, loaded with `glProgramBinary`, link-checked and queried for uniform locations in the background; renderer bind requests for a pending record are prioritised and wait briefly on the worker instead of compiling synchronously. Both fixed-function and programmable cached states use this path. Corrupt or incompatible binaries fall back to regeneration and are rewritten.
  - Removed `shader_cache_lock` from shader lookup/compile/bind and disk paths; it now protects only the short preload table/worker queue critical sections. Removed `save_thread`, per-binding program buffers/formats and per-eviction thread joins.
  - Added `GL_ARB/KHR_parallel_shader_compile` detection: shader stages compile without per-stage `COMPILE_STATUS` waits and the program waits once via `COMPLETION_STATUS_KHR`; the built-in display/surface-to-texture shader builder uses the same deferred pattern.
  - Native build (`scripts/build-native-xemu.ps1`), native tests (`scripts/native-test.ps1`: 30/30 unit including `test-xgrid-shader-cache` 3/3, 8/8 Xbox), first-party warning check, host include/provenance/port checks, C# build/tests (0 warnings, all green), `dotnet format`, InspectCode gate, localization audit, still-scene OpenGL/Vulkan render parity (`EC7517F2...`, byte-identical) and OpenGL/Vulkan snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0210-nv2a-gl-shader-preload-worker.patch`.
- Evidence:
  - Warm launch using an existing 45-entry cache generated by the previous code: new validator parsed the old format unchanged, all 45 entries preloaded with 0 render-thread cache misses across repeated `STATS` samples (hits 126,367 and 168,372), 0 shader compile warnings; an instrumented run loaded 44/45 programs (2.77 MiB) on the shared worker in 207 ms while the render thread only waited briefly for one requested state (the final requested entry was taken via the request-priority path).
  - Fresh cache with driver shader disk cache redirected to a temp path: baseline 21 compiles >16 ms totaling 3.09 s; final 21 compiles totaling 3.23 s under host noise. NVIDIA's GL 4.0 driver advertises both ARB/KHR parallel compile but still spends the work across `COMPLETION_STATUS_KHR` (about 315 ms) and `LINK_STATUS` (about 95 ms) for the largest program; the extension path removes our per-stage waits and enables driver concurrency where offered, while the cache/preload/worker changes remove per-shader threads and render-thread cache I/O.
  - Warm 900-guest-frame benchmark runs: compile warnings 0, `shaderCompileMs` 0. The final post-fix gate run passed with p99 64.03 ms, p50 29.63 ms and 1% low 16 fps (baseline 61.12/31.26/16), all reductions within the gate; earlier warm runs ranged from p99 60.4-65.0 ms / low 15-17 fps, with one host-noisy gate run failing (p99 75.1 ms / low 13 fps) and one 79%-loaded run failing while an immediate baseline run returned 60.9 ms / 16 fps, so host load remains the dominant p99 variable. Cache corruption integration test (random and truncated shader files) recovered by regenerating the affected shaders with no crash and restored the cache directory.
  - Warm dashboard/final core also validated by 3 repeated 900-frame runs after the frame-mailbox fence ownership fix (`0209`) without the previous `GL_INVALID_VALUE` assertion.

---

# P1 — High-value steady-state improvements

## P1-1 OpenGL query report polling holds `pfifo.lock`

- [x] Replace 1 ms polling under the PFIFO lock with event/fence-driven completion or poll outside the guest lock.
- Result:
  - Added a `process_pending_reports_unlocked` renderer capability. The OpenGL renderer opts in and the PFIFO thread drops `pfifo.lock` around `pgraph_process_pending_reports()` so guest PGRAPH/PFIFO MMIO does not wait behind GL report polling. Vulkan and NULL keep the locked path because Vulkan reads PFIFO DMA registers.
  - Each OpenGL ZPASS report with queries records one `GLsync` fence after them (`GL_SYNC_GPU_COMMANDS_COMPLETE`). Pending report polling now checks that fence once with `GL_SYNC_FLUSH_COMMANDS_BIT` (which also submits preceding draws so a report issued between flips finishes) instead of polling `GL_QUERY_RESULT_AVAILABLE` for every query each wakeup. Unexpected fence errors still fall back to query availability, and fences are deleted on completion, finalize and snapshot reset.
  - Empty reports complete without a fence; save-state drains still force query results regardless of fence state; query pooling/recycling is preserved.
  - Added `test-nv2a-gl-reports` to the Xbox native suite with 5 cases: fence polling avoids per-query polls and recycles queries, fence-error query fallback, empty report completion, save-drain ignoring the fence, and clear reset.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 9/9 Xbox), C# build/tests (0 warnings, all green), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene OpenGL/Vulkan render parity (`EC7517F2...`, byte-identical), OpenGL/Vulkan snapshot render checks (byte-identical) and the 900-guest-frame benchmark gate passed.
  - Patch record: `core/xemu-patches/0211-nv2a-gl-report-poll-unlocked.patch`.
- Evidence:
  - Before: `core/hw/xbox/nv2a/pfifo.c:541-568` held `pfifo.lock` across `pgraph_process_pending_reports()` and the 1 ms `qemu_cond_timedwait`; every wakeup polled `GL_QUERY_RESULT_AVAILABLE` for every query in `core/hw/xbox/nv2a/pgraph/gl/reports.c:131-145`.
  - After: `pfifo.c` releases `pfifo.lock` around the report pass, and a pending report with N queries issues one `glClientWaitSync` check per wakeup with 0 query-availability calls while the fence is pending (asserted by the native test). Guest MMIO (`pgraph_write`) takes `pfifo.lock` and no longer contends with GL report work.
  - Benchmark (`scripts/core-benchmark.ps1 -Disc 'E:\Microsoft Xbox\4x4 Evo 2 (USA).chd' -GuestFrames 900 -Runs 1 -Baseline benchmarks/core-benchmark/win-x64.json`): the standalone run passed with p50 31.26 -> 23.93 ms, p99 61.12 -> 61.78 ms, 1% low 16 -> 16 fps, first frame 1.48 -> 0.96 s; a final full-build rerun also passed at p50 23.59 ms / p99 60.62 ms / 1% low 16 fps (P0-10 final run before this change measured p99 64.03 ms / p50 29.63 ms). The short boot captures of the tested titles did not issue `GET_REPORT`, so report completion is covered by the focused native test rather than a game-frame benchmark.

## P1-2 Vulkan query report allocations and forced drains

- [x] Pool query reports/results and avoid forcing command-buffer drains for query completion.
- Result:
  - Replaced the per-report `g_malloc`/`g_free` in `pgraph_vk_get_report()`/`pgraph_vk_clear_report_value()` with a 64-node `QueryReport` chunk pool and free list. One chunk is preallocated at renderer init and another is added only when more than 64 reports are live; nodes are reused in place and released without allocation during normal processing. `pgraph_vk_finalize_reports()` frees the chunks once.
  - Preallocated the 1024-entry `uint64_t` query result buffer at renderer init. Report processing now reads query results with `VK_QUERY_RESULT_64_BIT` only after the producing fence completed, with no per-drain `g_malloc_n`/`g_autofree`, no `VK_QUERY_RESULT_WAIT_BIT` and no `VK_NOT_READY` retry loop.
  - Report submits (`VK_FINISH_REASON_STALLED`) now use the deferred-fence path in `pgraph_vk_finish()` like `PRESENTING` and `FLIP_STALL`: a report requested during an active command buffer submits the command buffer without waiting for its fence, and `pgraph_vk_process_pending_reports()` polls `vkGetFenceStatus()` until the fence signals before calling `pgraph_vk_wait_command_buffer()` to read/reset the query results. The query pool is not reset until `pgraph_vk_begin_command_buffer()` after that deferred fence has been reaped.
  - Added `test-nv2a-vk-reports` (gated on Vulkan builds) with 6 cases: report node/result buffer reuse and result flags, deferred report finish polling without a wait while the fence is pending, multi-report accumulation and clear, chunk growth past 64 reports, busy-FIFO deferral, and finish-reason deferral policy.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 10/10 Xbox), C# build/tests (0 warnings, all green), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene OpenGL/Vulkan render parity (`EC7517F2...`, byte-identical) and Vulkan snapshot render check (byte-identical) passed.
  - Patch record: `core/xemu-patches/0212-nv2a-vk-report-pool-async-drain.patch`.
- Evidence:
  - Before: `core/hw/xbox/nv2a/pgraph/vk/reports.c:55-84` allocated/freed a `QueryReport` per `GET_REPORT`/`CLEAR_REPORT_VALUE`; `reports.c:86-146` allocated `query_results` per drain with `g_malloc_n`/`g_autofree` and called `vkGetQueryPoolResults` with `VK_QUERY_RESULT_WAIT_BIT` in a `VK_NOT_READY` loop; `reports.c:148-162` called `pgraph_vk_finish(VK_FINISH_REASON_STALLED)` while `finish_defers_host_wait()` excluded `STALLED`, synchronously waiting the GPU fence inside report processing.
  - After: init allocates one 64-node report chunk and one 1024-entry result buffer; steady-state report/clear/process cycles allocate no memory, and query results are fetched once with `VK_QUERY_RESULT_64_BIT` after fence completion. The native test asserts the result buffer and node pointer are reused, `VK_QUERY_RESULT_64_BIT` is the only flag passed, and a pending report issues one deferred `finish` with zero wait-command-buffer calls until `vkGetFenceStatus` returns success.
  - Scene captures for the tested 4x4 Evo 2 boot did not issue `GET_REPORT`, so the report path is covered by the focused native tests; the Vulkan 300-guest-frame smoke run completed with p50 17.87 ms / p99 66.97 ms / 1% low 15 fps, and OpenGL/Vulkan parity/snapshot checks stayed byte-identical. Repeated OpenGL 900-guest-frame gate attempts ran while another host workload was active (concurrent dotnet/CHDSharp batches; CPU load varying from 5% to 80%): p99 ranged 71.86-132.26 ms and 1% low 8-14 fps versus the 61.12 ms / 16 fps baseline without an OpenGL code change; the P1-1 run on the same scene before P1-2 measured p99 60.62 ms / 1% low 16 fps.

## P1-3 Vulkan descriptor/uniform churn and fixed cap drains

- [x] Cache/upload only changed uniforms and descriptors; avoid draining when the 1024 descriptor-set ring fills.
- Result:
  - Replaced per-draw full `VshUniformValues`/`PshUniformValues` zeroing, setter application and UBO hashing with a per-binding cached uniform state. The cache tracks shader binding/hash plus surface shape, binding dimensions, scale and primitive mode; VSH arrays and computed values are compared against the cache, while PSH register-backed fields use the existing PGRAPH dirty-register map. Only dirty uniforms per stage are regenerated and copied into the stage UBO layout, and only changed stage UBOs/interp config are appended to the uniform staging ring.
  - Switched the VSH/PSH UBO descriptor bindings to `VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC`. Uniform-only changes upload a new stage slice and bind the existing descriptor set with updated dynamic offsets; descriptor sets are reallocated/written only for new command buffers, shader changes or texture changes.
  - Replaced the fixed `VkDescriptorSet descriptor_sets[1024]` and single descriptor pool with chunked pools/sets in `GArray`s (`PGRAPH_VK_DESCRIPTOR_CHUNK_SETS` = 1024, doubling as needed). Crossing the 1024-set boundary now allocates another pool/chunk instead of calling `pgraph_vk_finish(NEED_BUFFER_SPACE)`, so no GPU drain happens on descriptor-cap growth; the staging-buffer pressure drain remains for actual ring exhaustion.
  - `bind_descriptor_sets()` now passes the two dynamic UBO offsets and skips rebinding when the descriptor set, pipeline layout and both offsets are unchanged; the tracked bind is cleared with the rest of the dynamic draw state on command-buffer/pipeline transitions. Uniform cache is invalidated on shader eviction and through a new Vulkan `post_load` hook (which also marks shader state dirty after snapshot restore).
  - Added `test-nv2a-vk-uniforms` with 3 cases covering per-stage update selection/cache invalidation (post-load and eviction), dirty-mask coverage for all register-backed VSH/PSH uniforms and texture/surface changes, and dynamic-offset descriptor reuse, pool growth beyond 1024 sets without a finish drain, and staging-full drain/recovery.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 11/11 Xbox), C# build/tests (0 warnings, all green), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene OpenGL/Vulkan render parity (`EC7517F2...`, byte-identical) and Vulkan snapshot render check (byte-identical) passed.
  - Patch record: `core/xemu-patches/0213-nv2a-vk-uniform-cache-and-descriptor-pools.patch`.
- Evidence:
  - Before: `vk/shaders.c` rewrote every used uniform value every draw, hashed both module UBO allocations to detect changes and appended both full layouts plus config whenever any uniform changed; `pgraph_vk_update_descriptor_sets` called `vkUpdateDescriptorSets` for the full descriptor set on each uniform change and drained via `pgraph_vk_finish(NEED_BUFFER_SPACE)` when the fixed 1024-set array filled; `vk/draw.c` bound the descriptor set on every draw. A focused temporary validation build also compared cached/layout values against freshly computed full uniform values on every draw across 4x4 Evo 2, Halo, OutRun 2, 007 Nightfire, 50 Cent and the XGU scene samples with no mismatches.
  - After: steady-state uniform-only changes update only the dirty stage block and bind dynamic offsets without descriptor writes; descriptor-set growth uses chunked pools, and steady-state draws skip redundant descriptor binds. Native tests assert the exact dirty-mask bits, dynamic descriptor types/offsets, descriptor set reuse, pool growth at 1025 sets with no finish call, and staging-full finish recovery.
  - Benchmark (`E:\Microsoft Xbox\4x4 Evo 2 (USA).chd`, Vulkan, 300 guest frames, 3 alternating baseline/new runs): baseline medians p50 17.12 ms, p95 30.81 ms, p99 39.98 ms, 1% low 25 fps; new medians p50 16.88 ms, p95 27.05 ms, p99 35.46 ms, 1% low 28 fps (p95 -12.2%, p99 -11.3%, 1% low +12%). `E:\Microsoft Xbox\OutRun 2 (USA).chd`, Vulkan, 300 guest frames: p95 30.10 -> 28.31 ms, p99 37.04 -> 34.87 ms, 1% low 27 -> 29 fps, wall time 10.03 -> 9.27 s. On 7 alternating 900-guest-frame 4x4 Evo 2 pairs under host noise, average completion time to 900 guest frames improved 28.88 -> 27.88 s (3.5%) and average frame time 17.60 -> 17.47 ms; p50/p99 medians (26.48/76.33 vs 26.91/78.53 ms) stayed within the run-to-run host spread.

## P1-4 Vulkan framebuffer churn and 50-framebuffer drain

- [x] Cache/pool framebuffers across fence waits and remove the 50-entry drain.
- Result:
  - Replaced the fixed `framebuffers[50]` array, which was destroyed on every fence wait and drained with `pgraph_vk_finish(NEED_BUFFER_SPACE)` at 50 entries, with a keyed `GHashTable`/LRU framebuffer cache (`VkRenderPass`, color/zeta image views and scaled dimensions) in the Vulkan draw state. Repeated render passes reuse the cached `VkFramebuffer` across frames instead of calling `vkCreateFramebuffer`/`vkDestroyFramebuffer` per frame.
  - Added command-buffer use generations: entries used by the active or deferred-fence command buffer are protected from eviction, while older entries may be retired from the LRU when the cache exceeds its 128-entry soft bound. Cache growth never calls `pgraph_vk_finish`, and `pgraph_vk_wait_command_buffer`/`pgraph_vk_finish` no longer destroy all framebuffers after every submit.
  - Surface image destruction purges cached framebuffers referencing that image view before the view is destroyed; framebuffer cache finalization runs before render-pass destruction during renderer finalization. Render-pass changes invalidate/recreate the current framebuffer through the normal dirty path.
  - Native build, render parity (`EC7517F2...`, byte-identical GL/Vulkan), Vulkan and OpenGL snapshot render checks (byte-identical), 4x4 Evo 2 and OutRun 2 300-guest-frame smoke runs, native tests, C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks passed.
  - Patch record: `core/xemu-patches/0214-nv2a-vk-framebuffer-cache.patch`.
- Evidence:
  - Before: `vk/draw.c` created a framebuffer for each dirty surface/render-pass change into `framebuffers[50]`; `pgraph_vk_wait_command_buffer()` and the synchronous `pgraph_vk_finish()` path called `destroy_framebuffers()`, and `create_frame_buffer()` called `pgraph_vk_finish(NEED_BUFFER_SPACE)` when the array filled, causing per-frame create/destroy churn and GPU drains.
  - After: steady-state frames hit the keyed cache and reuse the same `VkFramebuffer`; LRU eviction only destroys entries outside the active/pending command-buffer generation. `E:\Microsoft Xbox\OutRun 2 (USA).chd` Vulkan 300-guest-frame runs: p95 29.50 -> 25.80 ms, p99 38.89 -> 30.21 ms, 1% low 26 -> 33 fps; 4x4 Evo 2 300-guest-frame pair runs kept p50 flat (~16.83 ms), p99 31.67 -> 30.39 ms and 1% low 31.5 -> 33 fps within host noise.

## P1-5 Vulkan fan/polygon index allocation per draw

- [x] Replace per-draw index allocations/copies with a reusable growable scratch arena.
- Result:
  - Replaced the `build_fan_indices()`/`build_fan_indices_from_elements()` allocating helpers with `write_fan_indices()`/`write_fan_indices_from_elements()` writers that generate directly into caller-owned memory.
  - Added `reserve_index_staging()` to reserve a region of the persistent mapped `BUFFER_INDEX_STAGING` ring and return the mapped pointer and device-visible offset. All four `pgraph_vk_flush_draw()` paths (draw arrays, inline elements, inline buffer, inline array) now generate or copy indices directly into the staging ring, removing the per-draw `g_new`/`g_free` for total and per-range fan arrays and the intermediate `memcpy`; the now-unused `pgraph_vk_update_index_buffer()` helper was removed.
  - Native build, render parity (`EC7517F2...`, byte-identical), Vulkan and OpenGL snapshot render checks (byte-identical), Vulkan smoke runs on 4x4 Evo 2, OutRun 2 and the alpha-blending/swizzle/vp-lighting XGU samples, native tests, C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks passed.
  - Patch record: `core/xemu-patches/0215-nv2a-vk-fan-index-staging.patch`.
- Evidence:
  - Before: every converted fan draw allocated `g_new(uint32_t, count)` in `build_fan_indices()`/`build_fan_indices_from_elements()` (and draw arrays additionally allocated a combined array and copied each per-range fan into it), then copied that temporary into the index staging buffer via `pgraph_vk_update_index_buffer()`, followed by `g_free()`.
  - After: `pgraph_vk_flush_draw()` performs zero heap allocations for fan/polygon indices; fan indices are written straight into the mapped index staging ring and bound at the returned offset. In the clean 300-guest-frame 4x4 Evo 2 pair, p50 improved 17.18 -> 16.88 ms and p95 29.96 -> 26.89 ms with p99 flat (36.88 -> 37.07 ms); host-contended OutRun 2 pairs showed p95/p99 improvements (30-39 ms -> 30-35 ms range) while other runs were affected by concurrent host/GPU noise, including one transient frontend exit failure that did not reproduce in two subsequent runs.

## P1-6 Vulkan SPIR-V cache lookup and compilation on render thread

- [x] Offload synchronous cache disk reads/SHA/glslang compilation and avoid blocking the render thread on the global compile lock.
- Result:
  - Added a bounded in-memory SPIR-V cache (4096 entries / 128 MiB LRU) shared by shader-module creation and pipeline prewarm, keyed by a lightweight source hash plus cache version, stage, API version and discard-demotion flag. Shader-module cache entries pass the existing `ShaderModuleCacheKey` LRU hash (`node->hash`) and pipeline prewarm recomputes the same `fast_hash(ShaderModuleCacheKey)` key, so the render thread no longer formats or SHA-256 hashes full GLSL for lookup; the unused per-module GLSL `strdup` was removed. Raw display/compute/utility shaders use a fast XXH3 source hash.
  - Added dedicated `nv2a.vk.spvl` cache-lookup/SHA and `nv2a.vk.spvc` compilation workers. Lookup reads and validates the on-disk cache without holding the glslang lock; misses move to the compile queue, which serializes glslang compilation under the existing global lock and queues async writes. Foreground requests are promoted to the head of the lookup or compile queue (including while a lookup is running, so a subsequent miss promotes the compile job), while pipeline-prewarm requests use the background tail. Cache hits return a shared `GByteArray` reference with no disk/SHA/compile work on the render thread, and lookup hits complete even while a background compile is blocked.
  - `pgraph_vk_cache_load()` validates in place and hands the read buffer directly to the `GByteArray` instead of copying the payload again; `pgraph_vk_cache_store_async()` copies the write job before taking the writer lock and rejects pushes after shutdown; renderer teardown stops the SPIR-V workers before draining the cache writer.
  - Added `test-nv2a-vk-spv-cache` with 4 cases (worker compile and shared memory hit off the main thread, disk hit skips compile, corrupt disk entry recompiles, disk lookup completes while the compile worker is blocked) and extended `test-nv2a-vk-uniforms` with keyed module/prewarm-priority assertions. Native build, `scripts/native-test.ps1` (30/30 unit, 12/12 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0216-nv2a-vk-spv-cache-worker.patch`.
- Evidence:
  - Before: `vk/glsl.c` formatted full GLSL into a cache key, computed SHA-256 and read/validated the SPIR-V file on the calling render thread; misses compiled synchronously under `glslang_compile_lock` and then queued an async write; `ShaderModuleInfo` duplicated GLSL; cache reads allocated a second payload buffer; async writer copied SPIR-V while holding its mutex; shader module cache/prewarm hashed full GLSL on the render path.
  - After: the render thread's cache-hit path is an in-memory lookup returning a shared SPIR-V buffer; lookup/SHA and glslang compilation run on separate worker threads, and the lookup worker is not blocked by an active background compile. Unit tests verify disk/compile callbacks run off the main thread, a memory hit reuses the same SPIR-V pointer without another disk read/compile/store, a disk hit skips compile, a corrupt cache entry recompiles, and a foreground disk lookup completes while the compile worker is blocked. Under concurrent host load (26-51%) fresh 300-guest-frame 4x4 Evo 2 runs stayed within run-to-run noise: final pair p50 16.85 vs 16.78 ms, p95 24.32 vs 21.26 ms, p99 31.22 vs 30.07 ms, 1% low 32 vs 33 fps (new vs baseline); an earlier 3-run alternating set medians were p50 16.93 vs 17.51 ms, p95 27.94 vs 32.82 ms, p99 35.96 vs 41.80 ms, 1% low 28 vs 24 fps. A warm-cache pair measured p50 16.76 vs 16.75 ms, p95 22.59 vs 23.36 ms, p99 31.38 vs 33.37 ms, 1% low 32 vs 30 fps. Occasional host-contended runs produced transient frontend no-frame exits or scheduling spikes and passed on rerun.

## P1-7 Vulkan first-use pipeline creation and prewarm contention

- [x] Remove remaining synchronous pipeline creation on first use where possible.
- Result:
  - Added a bounded 512-entry canonical interpreter pipeline cache (`vk/pipeline-cache.c/.h`) keyed by the static state that remains for interpreter pipelines: render-pass color/zeta formats, primitive/polygon modes, blend register and color write-mask bits. Shader program state, uniform layouts, dynamic state and GPL parts are shared, so equivalent interpreter variants reuse one `VkPipeline`.
  - Pipeline prewarm workers derive unique interpreter variants from the recorded pipeline usage (capped at 256, deduplicated) and build them ahead of regular recorded specialized jobs once interpreter shader initialization finishes; live specialized prewarm jobs keep highest priority. The render thread looks up the canonical interpreter cache on first use, creates and inserts synchronously only on a miss, and reuses shared pipeline handles across equivalent `PipelineBinding`s with a `shared_pipeline` ownership flag so cache eviction never destroys a cached pipeline; the interpreter cache is finalized before GPL part teardown.
  - Pipeline usage snapshots are persisted hottest-first by `last_use` so next-session prewarm prioritizes recently used pipelines; interpreter pipeline builds mark the worker compilation cache for shutdown merging.
  - Added `test-nv2a-vk-pipeline-cache` (3 cases: canonical key equivalence/distinctions and round-trip, cache reuse/duplicate/finalization ownership, and bounded 512-entry cache/full fallback). Native build, `scripts/native-test.ps1` (30/30 unit, 13/13 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0217-nv2a-vk-interpreter-pipeline-cache.patch`.
- Evidence:
  - Before: every first-use key using interpreter fallback called `create_pipeline_from_key(..., interpreter=true)` synchronously; equivalent interpreter variants differing only in shader state or irrelevant pipeline state each created separate pipelines; prewarm order was usage-array order rather than recency; prewarm workers only built recorded specialized pipelines.
  - After: a fresh 300-guest-frame 4x4 Evo 2 debug trace measured 6 canonical interpreter-cache misses followed by 5 hits across 11 first-use interpreter states, avoiding 5 synchronous interpreter pipeline creations; warm sessions consumed prebuilt specialized results for recorded keys, leaving the interpreter cache and prewarm for unrecorded/unready variants. In 2-run alternating 300-guest-frame 4x4 Evo 2 pairs under concurrent host load, fresh medians new vs baseline were p50 17.40 vs 18.46 ms, p95 29.09 vs 33.95 ms, p99 36.65 vs 53.62 ms, 1% low 28.5 vs 19 fps; warm-cache medians were p50 18.08 vs 19.52 ms, p95 28.16 vs 35.69 ms, p99 32.34 vs 42.12 ms, 1% low 34.5 vs 23.5 fps (host load varied across runs).

## P1-8 Vulkan pipeline/usage cache snapshots on render thread

- [x] Move remaining pipeline-cache merge/snapshot preparation off the render thread.
- Result:
  - Moved `vkCreatePipelineCache`, locked `vkMergePipelineCaches`, scratch-cache serialization and disk writing onto the existing `nv2a.vk.pcache` saver worker. The render thread's `pgraph_vk_save_pipeline_cache()` now only checks dirty/cadence and signals the worker instead of creating/merging caches on frame publication.
  - Added `PGRAPHVkState::pipeline_cache_lock` protecting the live pipeline cache across every render-thread pipeline creation entry point (clear, display, interpreter/specialized/fallback graphics, compute and GPL part creation) and the worker merge, with the handoff/flags guarded only briefly by the saver mutex.
  - Moved pipeline-usage snapshot serialization to the same worker: `pipeline_usage_lock` plus a generation counter protect the usage table, `prewarm_record_pipeline()` marks dirty/increments generation, and the worker builds the hottest-first `GByteArray`, writes `pipeline-usage.bin` and clears dirty only if the generation is unchanged and the write succeeded. The render thread no longer copies pipeline keys or allocates the usage snapshot.
  - Shutdown now stops the saver worker before joining prewarm workers, persists the latest usage and takes a final synchronous pipeline-cache snapshot if the prewarm merge or late pipeline creation left it dirty. Verified a 900-guest-frame seed run updated `pipeline-cache.bin` (756,589 bytes) and `pipeline-usage.bin` (146,324 bytes) before clean exit.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 13/13 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0218-nv2a-vk-offload-cache-snapshots.patch`.
- Evidence:
  - Before: `vk/renderer.c` called `pgraph_vk_save_pipeline_cache()` from `pgraph_vk_sync()` every presented frame; on dirty intervals the render thread called `pipeline_cache_snapshot_live()` (`vkCreatePipelineCache` + `vkMergePipelineCaches`) and `prewarm_persist_usage_async()` serialized/copied up to 512 full `PipelineRecordEntry` keys into a `GByteArray`.
  - After: the render-thread save path performs no Vulkan pipeline-cache calls, file I/O or full-key copies; the worker owns snapshot creation/merge/serialization and usage snapshot building. Two alternating 300-guest-frame 4x4 Evo 2 runs (new vs baseline medians) improved fresh p99 30.79 -> 26.24 ms and 1% low 32.5 -> 38 fps (p50 flat 16.71 ms, p95 19.68 -> 19.52 ms), and warm-cache p99 29.65 -> 24.58 ms and 1% low 34 -> 41.5 fps (p50 16.64 -> 16.66 ms, p95 19.94 -> 19.74 ms). Repeated 300-frame fresh-seed warm runs passed with p99 22.45-30.79 ms.

## P1-9 Vulkan/GL texture upload conversion, hashing and allocation

- [x] Reduce CPU conversion/allocation and avoid full-texture hashing on hot texture updates.
- Result:
  - Removed per-level decoded/converted texture allocations in the Vulkan upload path. `get_texture_layout()` now fills a stack `TextureLayout` with source pointers, decode dimensions, source pitch and decoded sizes; `upload_texture_image()` decodes S3TC, unswizzles, converts or copies rows directly into the mapped staging ring, reusing a per-renderer `TextureScratch` only for the swizzle-then-convert case. `VkBufferImageCopy` regions moved from a per-upload heap allocation to a bounded stack array, and uploads remain on the asynchronous aux command ring from P0-2 (no wait-idle).
  - Added reusable growable `TextureScratch` storage shared by the GL and Vulkan texture paths (`pgraph_texture_scratch_reserve/destroy`) and in-place conversion/decode helpers (`pgraph_convert_texture_data_into`, `s3tc_decompress_2d_into`, `s3tc_decompress_3d_into`). OpenGL now reuses scratch for each level's unswizzle/convert work instead of `g_malloc`/`g_free` per level, deduplicating the previous conversion/unswizzle branches while preserving border/cubemap offsets, unpack state and S3TC behavior.
  - Rewrote shared texture conversion row-wise: indexed I8 palette expansion advances source/destination rows directly, R6G5B5 uses row pointers, and YUY2/UYVY decode two pixels per iteration sharing chroma values with the same clamping arithmetic (odd widths still use the existing per-pixel helper) instead of branching on `x % 2` for every pixel.
  - Stopped full-texture hashing on unconditional upload paths in both Vulkan and GL. New bindings, `draw_time` regenerations and first uploads store an unknown hash and upload directly; dirty-page checks hash only existing bindings whose content may have changed. After two consecutive real content changes, hot streamed textures set `skip_content_hash` and regenerate from dirty-page tracking without hashing the full texture each update.
  - Added `test-nv2a-texture-processing` (7 cases): scratch growth/reuse/destroy, indexed/palette conversion with row pitch and wrapper parity, YUY2 and UYVY neutral conversion, R6G5B5 packing with guard bytes, non-converting passthrough, and 2D/3D S3TC decode-into including DXT1/DXT3/DXT5 alpha/color values, depth slices and guard bytes.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0219-nv2a-texture-upload-conversion-hash.patch`.
- Evidence:
  - Before: Vulkan `get_texture_layout()` allocated each decoded/converted level and `upload_texture_image()` additionally allocated `VkBufferImageCopy[]` before copying decoded data into staging and freeing it; GL `upload_gl_texture()` allocated unswizzled and converted buffers per mip level; both backends hashed full texture and palette data on new bindings, `draw_time` regeneration and every possibly-dirty bind.
  - After: steady-state uploads make no per-level decoded/converted heap allocations and no per-upload region-array allocation; only swizzle-plus-convert levels use the reusable scratch, and the heap remains untouched on fully direct paths. Allocation-free paths were verified by the conversion/scratch tests, and Vulkan/OpenGL still produce byte-identical reference and snapshot pictures.
  - Headless 300-guest-frame 4x4 Evo 2 Vulkan benchmark (three fresh-seed alternating runs, new vs baseline medians) stayed within host noise: p50 16.67 -> 16.75 ms, p95 19.40 -> 19.24 ms, p99 24.91 -> 25.58 ms, 1% low 40 -> 39 fps; warm-cache two-run medians p50 16.675 -> 16.65 ms, p95 19.66 -> 19.64 ms, p99 22.20 -> 21.98 ms, 1% low 45 -> 45.5 fps. A first fresh pair measured p99 32.29 -> 27.40 ms and 1% low 35 -> 38 fps. No material regression was observed.

## P1-10 Surface download/readback stalls

- [x] Remove synchronous readback waits and per-download temporary allocations where possible.
- Result:
  - Vulkan surface downloads now run as bounded batches: `plan_surface_download()` computes staging size/alignment and depth/stencil compute requirements into a reusable `GArray` of `SurfaceDownloadJob`s (merged up to 8 MiB or 64 surfaces). `flush_surface_download_batch()` finishes any current render command buffer once, grows compute/staging buffers as required, records all image transitions, downscale blits, image-to-buffer copies and depth/stencil pack compute passes into one auxiliary command buffer with aligned disjoint staging slices, submits once, waits once, then invalidates/copies/swizzles each result into VRAM. Per-download swizzle buffers are replaced by a reusable `TextureScratch`.
  - Batched lookup is used by dirty-surface downloads, pending guest/CPU downloads, range downloads before texture/vertex/blit reads, overlapping-surface invalidation, old-surface expiration and surface flush, collapsing multiple GPU submissions/waits into one per batch while preserving flags, dirty-client notifications and ordering.
  - OpenGL surface downloads use a persistent pool of 8 grow-only pixel-pack buffers (`PGRAPH_GL_DOWNLOAD_PBO_COUNT`) to queue `glReadPixels()` for up to eight surfaces before a single flush, then map/copy each PBO so CPU postprocessing overlaps remaining GPU readbacks. Swizzle, scale/shrink and temporary conversion buffers use a reusable `TextureScratch` instead of per-download `g_malloc`/`g_realloc`; the slow surface-to-texture fallback reuses that scratch for its temporary readback buffer, and `glo_readpixels()` vflip no longer allocates a temporary row. Pack-buffer bindings, pack row length/alignment, FBO attachments and dirty/upload flags are restored identically.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0220-nv2a-surface-download-batch.patch`.
- Evidence:
  - Before: Vulkan `download_surface_to_buffer()` allocated swizzle storage per surface and submitted/waited one auxiliary command buffer per downloaded surface; loops in pending downloads, dirty surface save/flush, overlap invalidation and generation expiration waited separately for every dirty surface. OpenGL `surface_download_to_buffer()` called synchronous `glReadPixels()` per surface, allocated swizzle storage per download and grew/reallocated the scale buffer on every call; `glo_readpixels()` allocated a temporary row for vflip.
  - After: multi-surface Vulkan downloads share one staging allocation and auxiliary submission/fence wait, and GL queues up to eight PBO readbacks per flush; steady-state single-surface downloads allocate no temporary heap buffers and reuse scratch/PBO storage. Snapshot render checks verify restored VRAM pictures remain byte-identical in both renderers.
  - Headless 300-guest-frame 4x4 Evo 2 Vulkan runs (new vs baseline medians) stayed within host noise: three fresh runs p50 16.70 -> 16.77 ms, p95 19.54 -> 20.09 ms, p99 31.14 -> 28.30 ms, 1% low 32 -> 35 fps; combined six warm-cache runs p50 16.69 -> 16.69 ms, p95 19.35 -> 19.46 ms, p99 22.24 -> 21.90 ms, 1% low 45 -> 45.5 fps. Three OpenGL runs were neutral: p50 16.64 -> 16.67 ms, p95 18.57 -> 19.00 ms, p99 21.26 -> 21.29 ms, 1% low 47 -> 47 fps (an initial two-run GL pair under heavy host contention had p99 58.49 vs 357.31 ms before the stable rerun). No material regression was observed.

## P1-11 OpenGL per-draw texture state churn

- [x] Cache active texture unit/bind/state and remove redundant binds and anisotropy calls.
- Result:
  - Added per-render-context active texture unit and per-unit/per-target bound texture caches (`pgraph_gl_active_texture()`, `pgraph_gl_bind_texture()`, `pgraph_gl_forget_texture()`, `pgraph_gl_bound_texture()`) so unchanged units, targets and textures issue no `glActiveTexture()`/`glBindTexture()` calls. Texture destruction and surface invalidation forget cached bindings before deleting objects to avoid stale name reuse.
  - Reworked `pgraph_gl_bind_textures()` to skip disabled and invalid stages entirely when all cached target bindings for that unit are already zero; `bind_null_texture()` now clears only non-zero cached targets on the required unit. Enabled stages use `ensure_texture_state()` to bind only when the desired texture is not already bound on that unit/target and to apply parameters only when `texture_parameters_match()` reports a difference.
  - Cached `GL_TEXTURE_MAX_ANISOTROPY_EXT` in `TextureBinding::max_anisotropy` so anisotropy is set only when it changes, and shared the min-filter remap/parameter comparison logic with application. Wrapped all render-context texture binds/active-unit changes in surface rendering, surface upload/download and texture generation paths; surface upload now reads the cached 2D binding instead of calling `glGetIntegerv(GL_TEXTURE_BINDING_2D)`.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0221-nv2a-gl-texture-state-cache.patch`.
- Evidence:
  - Before: every draw called `glActiveTexture()` for all four stages even when disabled and emitted four `glBindTexture(..., 0)` calls for every disabled stage; every enabled stage re-bound its texture unconditionally, re-applied cached parameters through full comparisons, and issued `glTexParameterf(GL_TEXTURE_MAX_ANISOTROPY_EXT, ...)` on every parameter application. Surface upload also queried GL for the current 2D binding each time.
  - After: steady-state draws with unchanged enabled stages and already-clear disabled units make no texture-unit, bind or parameter calls; surface-to-texture/render/upload paths keep the cache coherent across temporary binds and restores. In headless 300-guest-frame 4x4 Evo 2 OpenGL runs (six runs combined as new vs baseline medians, host load varied with some isolates at 3-4% 1% low), p50 16.705 -> 16.675 ms, p95 20.31 -> 19.02 ms, p99 27.84 -> 25.17 ms, and 1% low 36 -> 40 fps, showing lower driver-side tail overhead with byte-identical rendered output.

## P1-12 Per-draw dynamic state churn

- [x] Cache dynamic vertex-input state / uniform state and skip identical submissions.
- Result:
  - Added shared PGRAPH uniform dirty-mask helpers in `glsl/shaders.c/.h` (`used_mask`, `vsh_uniform_dirty_mask`, `psh_uniform_dirty_mask`) and switched both Vulkan and OpenGL uniform updates to them. The masks combine PGRAPH dirty-register ranges, cached `VshUniformValues`/`PshUniformValues` comparisons for state-memory uniforms, surface-shape/binding/scale/primitive changes and texture-scale changes.
  - OpenGL `update_shader_uniforms()` no longer zeroes full Vsh/Psh value blocks or compares every uniform every draw. It computes dirty masks first, fills only dirty uniform fields (copying cached values only when a partial field update is needed), compares/uploads only those fields, and updates the per-field cache in place. The register dirty map is now cleared after uniform update instead of before so dirty-register gating works on both fast and slow shader bind paths, including the second shader bind in the inline-buffer draw path; snapshot post-load invalidates the uniform cache and marks shader state dirty. Added cached surface-shape/binding/scale/primitive fields to `PGRAPHGLState`.
  - Vulkan dynamic vertex input uses a generation counter maintained by `pgraph_vk_bind_vertex_attributes()`, `pgraph_vk_bind_vertex_attributes_inline()` and unaligned-attribute remapping, incrementing only when descriptor contents change. `apply_draw_dynamic_state()` now skips 2EXT array construction, memsets and memcmp entirely when the generation and interpreter-shader mode match the cached dynamic state; on rebuild it avoids full-array memsets and copies only active entries. Descriptor-set binding already skips unchanged sets/layouts/offsets and remains in place.
  - Updated `test-nv2a-vk-uniforms` to exercise the shared uniform masks and texture-scale dirty handling through the new common helpers.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0222-nv2a-dynamic-state-caching.patch`.
- Evidence:
  - Before: Vulkan `apply_draw_dynamic_state()` constructed and zeroed both 16-entry `VkVertexInputBindingDescription2EXT` and attribute arrays and ran memcmp against cached state every draw even when attributes were unchanged; OpenGL zeroed both full uniform value structures, regenerated every uniform value and memcmp'd every uniform each draw; the GL dirty-register map was cleared before uniform generation.
  - After: unchanged Vulkan draws do no vertex-input array work when generation/interpreter mode is unchanged; unchanged GL draws skip value-block zeroing and full uniform scans, and dirty draws touch only changed uniform fields. Headless 300-guest-frame 4x4 Evo 2 OpenGL runs (new vs baseline medians over three runs under variable host load) changed p50 16.65 -> 16.70 ms, p95 19.60 -> 19.51 ms, p99 27.65 -> 25.48 ms, and 1% low 36 -> 39 fps. Two clean Vulkan runs were neutral within noise: p50 16.67 -> 16.71 ms, p95 19.46 -> 19.32 ms, p99 25.49 -> 25.79 ms, 1% low 39.5 -> 39 fps (earlier runs under host contention produced transient frontend no-frame/timeout exits and passed on rerun). No material regression was observed.

## P1-13 OpenGL per-frame context switches and fence overhead

- [x] Reduce GL context switches and sync overhead per presented frame.
- Result:
  - Removed the dedicated OpenGL display context (`g_nv2a_context_display`). The display pass now runs in the render context, so surface uploads, guest draws and the display draw are ordered by the same command stream without the cross-context upload fence, `glWaitSync()`, its extra `glFlush()`, or the two `SDL_GL_MakeCurrent()` calls per frame.
  - Display texture binds now go through the render-context active-unit/bound-texture cache. After the display pass, `pgraph_gl_sync()` restores the render framebuffer, VAO, cached shader program, active texture unit and cached fixed-function draw state through the new `pgraph_gl_restore_draw_state()` helper.
  - `pgraph_gl_init_display()` creates the display objects in the render context and restores the renderer bindings/program afterward; `pgraph_gl_finalize_display()` no longer switches contexts. The remaining display fence still orders window-context sampling, screenshots, readback and capture after the display draw.
  - Updated the presentation fence comment in `ui/xemu.c` to describe the renderer-owned fence.
  - Native build, `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests (0 warnings), `dotnet format`, InspectCode gate, localization audit, provenance/host-include/port/native-format checks, still-scene render parity (`EC7517F2...`, byte-identical) and Vulkan/OpenGL snapshot render checks (byte-identical) passed.
  - Patch record: `core/xemu-patches/0223-nv2a-gl-single-context-display.patch`.
- Evidence:
  - Before: every GL frame called `glo_set_current()` twice, created and waited on an inter-context upload fence (with an extra `glFlush()`), and kept a separate context for display resources.
  - After: one render context is current on the pfifo thread for both guest rendering and presentation, with no per-frame `MakeCurrent` call and no upload fence. Headless 300-guest-frame 4x4 Evo 2 OpenGL A/B runs (7 clean runs per binary) changed median p50 16.66 -> 16.66 ms, p95 18.99 -> 18.79 ms, p99 21.40 -> 21.23 ms, and 1% low 47 -> 47 fps, with no material regression and lower tail overhead. No GL errors occurred and rendered output stayed byte-identical.

## P1-14 OpenGL/Vulkan display scale/unswizzle temporary buffers

- [x] Reuse scale/unswizzle/repack buffers instead of allocating per upload/download.
- Result:
  - Added persistent `surface_upload_scratch` and `surface_download_fallback_scratch` arenas to the OpenGL renderer and removed the old `pgraph->scale_buf` reallocation path. Surface uploads now unswizzle and scale into the reusable upload arena, read padded linear surfaces directly from VRAM through `GL_UNPACK_ROW_LENGTH` instead of repacking every row, and downloads reuse the existing readback/download arenas including the PBO-map fallback.
  - Added shared SIMD row expand/shrink helpers in `pgraph/texture.c` (`pgraph_surface_scale_expand_row`, `pgraph_surface_scale_shrink_row`) with SSE2 fast paths for 1/2/4-byte pixels and factors 2/4/8 plus scalar tails/fallbacks; GL upload scaling and download downscaling now use these helpers.
  - Vulkan surface uploads unswizzle directly into the mapped staging-buffer slice instead of allocating a temporary buffer and copying it, and the batch download path keeps using its persistent scratch arena.
  - Added `test-nv2a-texture-processing` coverage for every 1..8 factor across 1..4-byte pixels and width tails with unaligned guard buffers.
  - Native build/tests, C# build/tests/format/InspectCode, localization, provenance/host-include/port/native-format gates passed. Default render parity (`EC7517F2...`) stayed byte-identical for both backends; scale-2 and scale-4 still snapshots were byte-identical between OpenGL and Vulkan and across save/load (`4E8FEF00...` and `1AA1D63A...`).
  - Patch record: `core/xemu-patches/0224-nv2a-surface-scale-scratch.patch`.
- Evidence:
  - Before: every GL surface upload allocated and freed unswizzle/repack buffers and reallocated the scale buffer, then ran scalar expansion loops; downloads used scalar shrink loops and the PBO fallback allocated a heap buffer; Vulkan uploads allocated and copied a full swizzle buffer per upload.
  - After: upload/download path scratch buffers are reused with no per-upload heap allocation in the tested paths. A focused 640x480 row-scaling trace measured 4-byte factor-2 expand 0.220 -> 0.065 ms (3.4x) and factor-4 0.780 -> 0.270 ms (2.9x); 2-byte factor-2 0.135 -> 0.035 ms (3.9x); 1-byte factor-2 0.190 -> 0.020 ms (9.5x); shrink factor-2 0.030 -> 0.015 ms (2x) for 4/2-byte pixels and 0.030 -> 0.010 ms for 1-byte; factor-3 scalar fallback stayed equivalent. Headless 300-guest-frame scale-4 OpenGL A/B runs were neutral (p50 16.64 -> 16.63 ms, p95 18.51 -> 18.66 ms, p99 25.16 -> 23.16 ms, 1% low 41 -> 44 fps over clean pairs); no material regression was observed.

---

# P2 — Media, CPU, build and secondary tuning

## P2-1 Compressed-media decode cache linear scans and prefetch lock

- [x] Replace linear scans with hash/direct-map + LRU list and reduce lock wait behind in-flight prefetch.
- Result:
  - Replaced the decode cache's per-operation linear scans (`find_entry`, `find_invalid`, `evict_oldest`) with a chained hash table keyed by block number, an intrusive free list of invalid entries, and a doubly linked LRU list of valid entries. Lookup, touch, eviction and slot allocation are now O(1) under the cache lock; pending entries stay in the hash table for waiter wakeups but are not evictable.
  - Prefetch now snapshots the decode callback/opaque and cancellation generation under lock. Non-sequential/random access cancels the queued prefetch immediately, guest calls take priority over starting new prefetch jobs, and an unstarted prefetch job is abandoned if canceled before entering the decoder. A decode already in flight completes into its reserved entry and is retained as a valid cached block, but is not counted as read-ahead if the sequence was canceled; queued following blocks are not decoded.
  - `xgrid_decode_cache_set_readahead(0)` and reset cancel and broadcast waiters; reset waits out an active worker before reinitializing the hash/free/LRU state. Failure paths unlink pending entries and report errors without poisoning the stream.
  - Added unit tests for deterministic LRU eviction order and random-seek cancellation behind a blocked in-flight prefetch (asserting the queued next prefetch is never decoded, the in-flight block remains cached, and the requested seek succeeds).
  - Documentation updated in `docs/development/core.md` and `docs/reference/upstream-differences.md`.
- Evidence:
  - Before: every cache hit, miss and eviction walked up to all `capacity` entries under the cache lock; the prefetch worker could continue decoding the queued old stream after a random seek while a guest miss waited behind it on `decode_lock`.
  - After: a focused old-vs-new benchmark of the same cache API and decoder measured capacity-256 hits at 75 -> 13 ns/get (~5.8x faster), capacity-64 miss/evict cycles at 110 -> 80 ns/get (~1.4x), and capacity-256 miss/evict cycles at 280 -> 80 ns/get (~3.5x). Unit tests pass (6 subtests), including the random-seek cancellation case that leaves at most the one in-flight prefetch decode before the requested block.
- Test gate: native `test-xgrid-decode-cache`.

## P2-2 Non-TCG forced surface upload path

- [x] Audit the `!tcg_enabled()` forced full-surface upload path used outside default TCG execution.
- Result:
  - Verified that no product configuration can set `tcg_enabled()` false: the Windows release build has only `CONFIG_TCG` (no KVM/WHPX/HVF accelerator in `config-host.h`), the Linux/macOS build scripts keep TCG enabled, the shipping core executable name selects TCG first by default, and the shell launch plan/config never emits `-accel` or `machine accel=`. `tcg_allowed` is set by TCG accelerator initialization before machine/board init and `nv2a_init`.
  - Documented the audit and the developer-only nature of the `!tcg_enabled()` forced surface upload/download fallbacks in `docs/development/core.md` ("Accelerators and non-TCG fallbacks"). Code behavior left unchanged so product TCG dirty tracking is unaffected and manually selected non-TCG developer runs keep their correctness fallback.
- Evidence:
  - Before: `gl/display.c` and `vk/display.c` pass `force = !tcg_enabled()`, and surface updates/downloads have `!tcg_enabled()` branches; their reachability from the product was unverified.
  - After: audit establishes these branches are unreachable from product launches; no product code path changes and all existing TCG dirty-tracking/upload gates remain intact.

## P2-3 Display settings mutex calls per frame

- [x] Reduce repeated settings getter locks on render/overlay path if profiling shows measurable overhead.
- Result:
  - Added a seqcount-protected lock-free snapshot of all effective settings values and winning sources to `XGridSettings`. The snapshot is built under the settings lock only when the settings revision changes (layers/control/env/TOML updates now bump the revision under the same lock); steady-state `xgrid_settings_get` reads the snapshot without taking the settings mutex.
  - Added `xgrid_settings_snapshot` / `xgrid_setting_snapshot` batch APIs. `xgrid_present_overlay_options`, `xgrid_present_color` and `xgrid_present_geometry` now resolve their fields from one consistent snapshot copy instead of separate getter locks; frame-limit, frame-skip, filter and overlay flag getters used by the render loop are also lock-free.
  - Added `test-xgrid-settings` snapshot/revision coverage and a `test-xgrid-command` presentation snapshot test covering colour, geometry and overlay style updates.
  - Documentation updated in `docs/development/core.md` and `core/xgrid-core/README.md`.
- Evidence:
  - Before: every settings getter took `settings->lock`; a presented frame with the overlay active took 20 mutex locks across colour (4), geometry (2), filter (1), overlay flags (4), overlay style (6) and frame pacing (3); without overlay it still took 14.
  - After: steady-state presentation reads take zero settings mutexes; one settings lock is taken only to rebuild the snapshot after a control change. A focused old-vs-new benchmark of the settings and display modules measured the common presented-frame getter set at roughly 125-154 -> 70-80 ns and the overlay-active set at roughly 170-223 -> 73-105 ns per frame (repeated runs), with no per-frame lock acquisitions.
- Test gate: native `test-xgrid-settings` (10 subtests) and `test-xgrid-command` (11 subtests).

## P2-4 Headless pixel-mode full-frame copies

- [x] Optimize pixel-mode shared-memory sink if headless screenshots/recording need it.
- Result:
  - Added SSE2 row conversions in `xgrid-frame.c` for BGRA8-to-RGBA8 opaque, RGBA8-to-RGBA8 opaque and RGB565-to-RGBA8, and exported `xgrid_frame_row_rgba8_to_bgra8()` for the display sink; scalar tails keep the portable fallback.
  - `xgrid_display_publish_rgba()` now swizzles each row directly into the shared section through that helper. `xgrid_display_publish()` keeps its reversed-row copy; the counters-only path is untouched.
  - `ui/xemu.c` now reuses one grow-only CPU readback buffer for both GL and Vulkan full-pixel sink publication and TAS memory-surface hashing instead of allocating and freeing a full frame per publication; it is freed in `display_finalize()`.
  - Added `xemu_vk_present_read_pixels_into()` (real Vulkan and stub) and refactored the Vulkan readback to copy mapped rows directly into top-down destination order without a `std::vector` frame copy or per-row temporary storage. The screenshot wrapper shares the same helper.
  - Added unit coverage for every width 1..19 across BGRA8, RGBA8 and RGB565 with padded strides and unaligned row swizzles, plus a shared-memory sink test covering row reversal, RGBA-to-BGRA conversion with alpha preservation and header/counter updates.
  - Validation: native `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), C# build/tests, `dotnet format`, InspectCode gate, localization, provenance/host-include/port/native-format checks, `scripts/render-parity-check.ps1` byte-identical (`EC7517F2...`) for GL/VK snapshot and cross-renderer, `scripts/display-sink-check.ps1` full-pixel GL sink PASS, Vulkan full-pixel sink produced `640x480 stride=2560 frame=3`, and `scripts/core-benchmark.ps1 -GuestFrames 300 -Runs 1` PASS (52.31 fps, p99 38.28 ms). Patch record: `core/xemu-patches/0225-ui-pixel-sink-readback-reuse.patch`.
- Evidence:
  - Before: `xgrid-display.c:875-907` copied rows reversed with memcpy, `xgrid-display.c:909-932` converted RGBA-to-BGRA scalar per byte, and `xgrid-frame.c:39-124` converted frames scalar per pixel. `ui/xemu.c` allocated/freed a full frame per GL sink readback and the Vulkan readback copied mapped memory into a vector, flipped it in place with a row temporary, allocated a result buffer and copied again before the scalar sink conversion.
  - After: focused 1280x720 old-vs-new benchmark (three alternating runs per binary) measured `publish` 63.4 -> 62.7 us/frame (memory-bound reversed copy unchanged), `publish_rgba` 569 -> 121 us/frame (~4.7x), BGRA8-to-RGBA8 564 -> 120 us/frame (~4.7x), RGBA8 opaque 207 -> 64 us/frame (~3.2x), RGB565-to-RGBA8 1123 -> 280 us/frame (~4.0x), and counters-only 14.4 -> 14.4 ns/frame (unchanged), with identical destination hash `4735cf68492d974e`. The Vulkan sink path also drops the intermediate vector and full-frame copy; the GL path no longer allocates or frees a frame buffer per publication.

## P2-5 Release build profile: LTO, assertions, QOM debug, hardening flags

- [x] Benchmark aggressive release build profiles while preserving reproducibility and correctness.
- Result:
  - Benchmarked four Windows x64 core profiles on the fixed 300-guest-frame `xgu-distance_fog_ffp` scene (fresh HDD copy, alternating order, six runs per variant): baseline non-LTO with release hardening, LTO, LTO with runtime QOM cast debugging disabled, and non-LTO with the two hardening flags disabled.
  - Release builds now default to `-Db_lto=true -Dqom_cast_debug=false` on Windows x64 and Linux (`scripts/build-native-xemu.ps1` / `.sh`). `-NoLto`/`--no-lto` and `-QomCastDebug`/`--qom-cast-debug` restore the conservative profile; Windows ARM64 keeps its proven non-LTO default unless `-Lto` is passed. Instrumented Linux builds (`--sanitize`, `--tsan`, `--coverage`) keep LTO off and runtime QOM cast debugging on unless `--lto` is forced.
  - Standard assertions stay enabled: QEMU rejects `NDEBUG` and `G_DISABLE_ASSERT` at compile time (`include/qemu/osdep.h`), so `b_ndebug` stays false. Debug info stays in local builds for crash diagnostics.
  - Retained `-ftrivial-auto-var-init=zero` and `-fzero-call-used-regs=used-gpr`: disabling both showed no measurable gain beyond host variance. PGO remains a future candidate because release packaging has no reproducible two-pass profile workflow.
  - Final default build: `scripts/build-native-xemu.ps1` produced a 27.6 MB `XGridCore.exe`; `scripts/native-test.ps1` passed 30/30 unit and 14/14 Xbox tests (the test targets were rebuilt under LTO with cast debugging off), `scripts/core-smoke.ps1` passed, `scripts/render-parity-check.ps1` stayed byte-identical (`EC7517F2...`) in GL/VK snapshot and cross-renderer checks, and the script/doc checks (`bash -n`, provenance, localization, host-include, port-manifest, native-format) passed. Documentation updated in `docs/development/building.md`, `docs/development/core.md` and `docs/development/quality-gates.md`.
- Evidence:
  - Baseline profile was `buildtype=debug`, `optimization=2`, `debug=true` (`-O2 -g`), `b_ndebug=false`, `qom_cast_debug=true`, `b_lto=false`, with both hardening flags on.
  - LTO: unstripped core shrank 156,554,994 -> 28,834,301 bytes (-81.5%), `.text` 13.15 -> 12.28 MiB (-6.6%), `.rdata` 3.63 -> 2.92 MiB (-19.6%), `.debug_info` 89.10 -> 1.02 MiB; full build took 195-277 s baseline vs 342-520 s LTO. Scene medians (p50/p95/p99/1% low) were baseline 16.67 ms / 18.73 ms / 21.33 ms / 47 fps, LTO 16.68 ms / 18.71 ms / 21.48 ms / 46.5 fps, and LTO with `qom_cast_debug=false` 16.69 ms / 18.55 ms / 20.44 ms / 49 fps; occasional first-frame host spikes affected individual runs but no profile regressed.
  - QOM cast debugging off removed runtime object cast-cache walks on the release path and measured ~0.9% lower p95, ~4% lower p99 and ~2.5 fps higher 1% low versus baseline (within host noise, directionally consistent), while sanitizer/TSan/coverage builds keep it on.
  - Hardening flags off measured 16.68 ms / 18.84 ms / 22.88 ms / 43.5 fps medians (with host-spike outliers); p50/p95 were neutral and there was no gain, so both flags remain enabled.

## P2-6 Shell/UI polling overhead (low priority)

- [x] Coalesce redundant shell statistics/event polling only if profiling shows measurable core impact.
- Result:
  - `XemuCoreSession.PollCoreEvents` advances the sequence past every polled event but delivers only the newest `StatsTick` per 250 ms monitor batch through `CoalesceMonitorEvents`; non-tick events keep their order and batches without duplicate ticks keep the original list. Stats ticks skip the per-event Serilog line because the Activity log never recorded them.
  - `MainWindowViewModel.OnCoreEvent` coalesces statistics ticks with an `Interlocked` pending flag so a busy UI dispatcher queues at most one `PollCoreStatistics()` callback for the newest snapshot.
  - `PollCoreStatistics()` still mirrors title memory/patches and Vulkan readiness on every delivered snapshot, but formats the three Activity header strings and samples/formats the host-load line only when `IsLogsPage` is true. Navigating to Activity refreshes both immediately from the latest snapshot, session stop still clears the mirrored state, and `BuildDiagnosticsExport()` formats the stored `ExtendedCoreStatistics` on demand so export is unchanged while hidden.
  - Added `CoalesceMonitorEvents` unit tests for newest-tick selection, order preservation and unchanged single/no-tick batches in `tests/XGrid.Frontend.Tests/XemuCoreSessionTests.cs`.
  - Validation: solution build (0 warnings, 0 errors), full `dotnet test` (all suites pass including 1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate (0 new findings), and documentation/architecture updated.
- Evidence:
  - Before: the core emitted a `StatsTick` every 100 ms while the monitor polled every 250 ms; every queued tick posted a UI callback, sent a `STATS` request and formatted `CoreStatisticsText.FormatPrimary`/`FormatCache`/`FormatAudio` even while Activity was hidden. Each tick also wrote a Serilog information event (the Activity page itself discarded it).
  - After: a focused simulation of one second with 11 tick/event entries across four 250 ms polls reduced `STATS` requests from 11 to 4 (-64%), Activity string-format calls from 33/s to 0/s while hidden and 12/s while visible (-64%), and left at most one pending UI poll; a three-string format set measured ~4.7 us in the harness. The default shell no longer pays statistics formatting allocation or tick log churn unless Activity is open; core frame pacing is untouched.

---

# P3 - Follow-up profiling after P0-P2

## P3-1 Near-millisecond poll deadline busy-wait

- [x] Stop the non-`ppoll` main loop from busy-spinning a core for near-millisecond poll deadlines when a rounded `g_poll` wait is already close.
- Result:
  - Added a 250 microsecond rounding tolerance to `qemu_poll_ns()`: the existing short busy-wait now runs only when `qemu_timeout_ns_to_ms()` would delay the deadline by more than 250 us. Deadlines between 0.75 ms and 1 ms therefore sleep in `g_poll` for 1 ms, while shorter deadlines and 1-1.25 ms deadlines keep their precise spin. The Windows timer period is already set to 1 ms by `os_setup_early_signal_handling()`.
  - Recorded upstream edit `core/xemu-patches/0226-util-poll-near-ms-sleep.patch`, updated `docs/reference/upstream-differences.md`, `docs/development/core.md` and `wiki/Performance.md`.
  - Validation: native `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), solution build (0 warnings, 0 errors), full `dotnet test` (all suites pass, including 1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate (0 new findings), localization audit, dependency manifest, tree provenance, host-include boundary, port manifest and native-format checks, `scripts/core-smoke.ps1` PASS, `scripts/headless-check.ps1` PASS (557 frames in 11.03 s), render parity with `-BootSeconds 15 -SkipAnchors` PASS (GL and Vulkan snapshots byte-identical before/after load and cross-renderer `EC7517F2...`), recording check PASS on OpenGL and Vulkan (NVENC H.264 + 48 kHz stereo PCM, 0 ms start offset/drift), `scripts/save-state-check.ps1` PASS (slot `xgrid-slot-FFFF0002-1`), and `scripts/core-benchmark.ps1 -GuestFrames 300` PASS.
- Evidence:
  - Before: Windows ETW CPU sampling of a 300-guest-frame `xgu-distance_fog_ffp` run (41 s trace, 28,500 XGridCore samples) attributed 7,186 samples (25.2%) to `os_host_main_loop_wait`, of which 6,679 were in `__divti3`/`u128_div_rem` from `get_clock()` converting QueryPerformanceCounter inside the spin loop; the main-loop thread alone took 7,462 samples. A temporary timeout histogram over 11,778 `qemu_poll_ns` calls found 5,301 deadlines in the 0.75-1 ms bucket, 5,629 non-positive polls, 3 polls above 25 ms, and only 845 positive polls below 0.75 ms; the sub-1.25 ms timer deadline callbacks were dominated by `pit_irq_timer` (10,677) and `audio_timer` (1,085).
  - After: on fixed `--frames 300` benchmark runs (fresh HDD copy, warm data directory, alternating baseline and patched binaries), baseline core CPU time was 22.5-23.1 s (user 16.8-16.9 s, kernel 5.6-6.3 s) and patched core CPU time was 18.4-18.6 s (user 12.1-12.6 s, kernel 6.0-6.3 s), a 17-20% reduction in process CPU per run. Frame-time medians stayed at p50 16.6-16.8 ms, p95 19.2-19.3 ms on clean pairs and p99 27.6-29.3 ms; one patched run had a host-noise p95 of 28.7 ms with no CPU increase. The guest-frame benchmark tail's occasional `StepAndWaitForFrame` wait varied independently of the binary.

## P3-2 OpenGL sampler and uniform cache per shader binding

- [x] Stop OpenGL shader binding switches from re-querying every texture sampler uniform and re-uploading unchanged uniform values through a single global cache that invalidates on each program switch.
- Result:
  - Added `ShaderBinding.sampler_uniforms_set` so `set_texture_sampler_uniforms()` runs on the shader-creation path and first bind (or after cache init/eviction), not on every binding switch; it no longer calls `glGetUniformLocation` for all four samplers on every switch.
  - Replaced `PGRAPHGLState`'s single uniform cache with a bounded 32-slot MRU table keyed by `ShaderBinding`; each slot holds the uploaded VSH/PSH values plus the surface shape, binding dimensions, scale and primitive mode they were uploaded for. VSH uniforms compare against the binding's slot; PSH uniforms are re-evaluated whenever the bound program changes because their register dirty flags are shared, after which unchanged values still skip `glUniform*` uploads. Slots are forgotten on shader-cache init/eviction and cleared by `pgraph_gl_uniform_cache_reset()` on snapshot post-load.
  - `apply_uniform_updates()` now calls `ASSERT_NO_GL_ERROR()` only when it actually issued a uniform command; a compare-only pass cannot add a GL error.
  - Recorded upstream edit `core/xemu-patches/0227-nv2a-gl-uniform-cache-per-binding.patch`, updated `docs/reference/upstream-differences.md`, `docs/development/core.md` and `wiki/Performance.md`.
  - Validation: native `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), full solution build (0 warnings, 0 errors), full `dotnet test` (all suites pass, including 1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate (0 new findings), localization audit, dependency manifest, tree provenance, host-include boundary, port manifest, native warning and native-format checks, `scripts/core-smoke.ps1` PASS, `scripts/headless-check.ps1` PASS (1758 frames in 31.06 s), render parity with `-BootSeconds 15 -SkipAnchors` PASS (GL and Vulkan snapshots byte-identical before/after load and cross-renderer `EC7517F2...`), `scripts/save-state-check.ps1` PASS (slot `xgrid-slot-FFFF0002-1`), recording check PASS on OpenGL and Vulkan (NVENC H.264 + 48 kHz stereo PCM, 0 ms start offset/drift), and `scripts/core-benchmark.ps1 -GuestFrames 300` PASS (p50 16.65 ms, p95 18.70 ms, 50.91 fps).
- Evidence:
  - Before: Windows ETW CPU sampling of a 300-frame `xgu-distance_fog_ffp` run attributed 1,331 of 17,931 XGridCore samples (7.42%) to `set_texture_sampler_uniforms`, mostly repeated `glGetUniformLocation` calls on shader binding switches. The single global uniform cache was invalidated whenever the binding changed, so alternating programs re-uploaded every used uniform.
  - After: the same 300-frame ETW profile shows `set_texture_sampler_uniforms` at 0 of 16,903 XGridCore samples (0.00%). On three alternating fresh-HDD `--frames 300` pairs, baseline core CPU averaged 18.75 s (18.34-19.02 s) versus 17.12 s (16.55-17.53 s) patched, 8.7% less core CPU per run; p50 stayed 16.6-16.7 ms on both, p95 was 18.84-19.02 ms baseline versus 18.39-18.56 ms patched, and p99 was 28.12-29.93 ms baseline versus 21.98-23.14 ms patched (guest frames 277-280). The remaining uniform-path cost is mostly `glGetError` for genuinely changed VSH constants.

## P3-3 Frame-boundary OpenGL error polling

- [x] Stop hot OpenGL uniform uploads from polling `glGetError()` after every changed batch; keep error detection at frame boundaries in release builds and immediate checks in development builds.
- Result:
  - `apply_uniform_updates()` now keeps its immediate `ASSERT_NO_GL_ERROR()` only under `XEMU_DEBUG_BUILD`; release builds do not cross into the driver for every changed VSH uniform batch.
  - Release builds drain the sticky GL error queue once per guest flip in `pgraph_gl_flip_stall()` after `glFlush()`, and once at renderer finalization before tearing down GL objects. Existing per-frame display checks continue to cover the display pass; a uniform error remains pending until the next flip/finalize boundary.
  - Recorded upstream edit `core/xemu-patches/0228-nv2a-gl-batch-error-checks.patch` and updated `docs/reference/upstream-differences.md` and `docs/development/core.md`.
  - Validation: native `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox), full solution build (0 warnings, 0 errors), full `dotnet test` (all suites pass, including 1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate (0 new findings), localization audit, dependency manifest, tree provenance, host-include boundary, port manifest, native warning and native-format checks, `scripts/core-smoke.ps1` PASS, `scripts/headless-check.ps1` PASS (4804 frames in 31.54 s), render parity with `-BootSeconds 15 -SkipAnchors` PASS (GL and Vulkan snapshots byte-identical before/after load and cross-renderer `EC7517F2...`), `scripts/save-state-check.ps1` PASS (slot `xgrid-slot-FFFF0002-1`), recording check PASS on OpenGL and Vulkan (NVENC H.264 + 48 kHz stereo PCM, 0 ms start offset/drift), and `scripts/core-benchmark.ps1 -GuestFrames 300` PASS (p50 16.66 ms, p95 19.33 ms).
- Evidence:
  - Before: the P3-2 300-frame `xgu-distance_fog_ffp` ETW profile attributed 2,203 of 16,903 XGridCore samples (13.03%) to `apply_uniform_updates`, dominated by `glGetError()` after changed uniform uploads on each draw.
  - After: a candidate 300-frame ETW profile attributed 132 of 16,969 samples (0.78%) to `apply_uniform_updates` (`pgraph_gl_bind_shaders` 2.05%, `pgraph_gl_draw_begin` 5.01%). On four alternating fresh-HDD `--frames 300` pairs, baseline core CPU averaged 17.87 s (17.11-18.83 s) versus 15.99 s (15.23-17.72 s) patched, 10.5% less core CPU per run; kernel time fell from 5.1-5.5 s to 3.2-3.8 s on clean runs. Patched p50 stayed 16.62-16.75 ms with p95 18.34-18.87 ms on clean runs; baseline suffered host-load p50/p95 spikes in several pairs.

## P3-4 Vulkan whole-frame vertical flip while VGA/2D and 3D display paths alternate

- [x] Stop a VGA-uploaded display image from being published through the mailbox path that assumes a native bottom-up 3D display image, which made the presenter vertically flip top-down 2D/VGA frames.
- Result:
  - `pgraph_vk_sync()` now aborts the mailbox publish when `pgraph_vk_render_display()` left the display image untouched with `vga_valid` set; the VGA fallback presents that upload with its existing `flip=true` path instead. The guard covers pure 2D/VGA updates and repeated guest flips that previously published the stale top-down image as a native 3D frame.
  - The flipped frames flickered whenever a game alternated VGA updates and renderer sync frames. In 4x4 Evo 2 the 640x480 VGA logo/menu frames were top-down; the consumer assumed mailbox frames were bottom-up and flipped them, showing whole-frame upside-down images.
  - Recorded upstream edit `core/xemu-patches/0229-nv2a-vk-vga-display-orientation.patch` and updated `docs/reference/upstream-differences.md`.
  - Validation: `XGRID_TRACE_PRESENT=1` before the fix logged hundreds of `sync published vga-valid image` events and the consumer saw `origin=mailbox flip=0 640x480` frames; after the fix the same boot/menu run logged zero such mailbox frames while keeping upright 640 VGA fallback frames. A full 113 s hidden display-sink capture through boot, menus and race had no whole-frame vertical-flip frames (the two orientation-scored transition candidates were ordinary scene cuts). The final clean LTO core also completed a 75 s hidden Vulkan run through boot, intro, menus and race with upright 1280x960 snapshots and no crash, and its 640x480 VGA fallback frames were upright in a `hello.iso` capture reading `Hello nxdk!`. Final gates recorded below.
- Evidence:
  - The 17:19 user screenshots from the installed Vulkan build showed 3440x1440 fullscreen 4x4 Evo 2 intro/menu frames rotated vertically; rotating them back restored readable Terminal Reality, Nissan and 4x4 Evo 2 text.
  - A hidden Vulkan display-sink run reproduced flipped 640x480 frames and the trace showed `pgraph_vk_sync()` publishing `r->display.vga_valid` 640x480 images into the frame mailbox; `gl_render_frame()` then treated the mailbox frame as a 3D display image (`flip_required=false`).
  - The v0.8.1 core kept a single display image at 1280x960 in the same scenes (mostly 3D mailbox frames); presentation update gating in later builds made the VGA fallback common, multiplying the latent orientation mismatch.

## P3-5 Vulkan auxiliary fence `VK_NOT_READY` treated as fatal

- [x] Treat a busy auxiliary command-ring fence as normal while scanning for a free slot instead of asserting through `VK_CHECK`.
- Result:
  - `acquire_aux_slot()` now ignores `VK_NOT_READY` from `vkGetFenceStatus()` and continues the ring scan; only real errors go through `VK_CHECK`, and a full ring still waits on the oldest slot it reuses.
  - Recorded upstream edit `core/xemu-patches/0230-nv2a-vk-aux-slot-not-ready.patch` and updated `docs/reference/upstream-differences.md`.
  - Validation: a long hidden Vulkan display-sink run no longer aborts at `vk/command.c:152` while acquiring an auxiliary slot; the final clean LTO core completed the 75 s hidden Vulkan run and a 49 s recording run with no `vk_result` assertion. Final gates recorded below.
- Evidence:
  - The hidden shared-display-sink run reproduced `vk_result = 1 at core/hw/xbox/nv2a/pgraph/vk/command.c:152` (`Assertion failed: vk_result == VK_SUCCESS`) during race loading, because `vkGetFenceStatus()` returns `VK_NOT_READY` (1) for every slot still in flight.

## P3-6 Vulkan readback slots allocated from uncached host memory

- [x] Allocate Vulkan readback/capture slots from coherent host-cached memory when available and copy RGBA pixels with 32-bit loads.
- Result:
  - `ensure_readback_slot()` now requests `HOST_VISIBLE | HOST_COHERENT | HOST_CACHED`, falling back to `HOST_VISIBLE | HOST_COHERENT` when a driver offers no cached type. On the NVIDIA RTX 4070 the old code selected the write-combined host heap (memory type flags `0x6`), while the cached coherent type (`0xe`) is available.
  - `VkCaptureAcquire()` reads each pixel as one aligned 32-bit load instead of three byte loads before converting to RGB8. The earlier byte loop took 362 ms per 1280x960 frame from the write-combined mapping; after the cached allocation and word loads the same copy measured about 1.0-1.5 ms.
  - No upstream patch record is needed: `ui/xemu-vk-present.cc` is an XGrid-native presenter file. Updated `docs/development/core.md`, `docs/reference/architecture.md` and `core/xgrid-core/README.md`.
  - Validation: a 3 s Vulkan recording captured 174 frames at capacity (file duration 2.90 s at 60 fps, release cadence ~16.5 ms) where the same test before the change captured 10-15 frames; hidden full-pixel sink runs now publish the fast 3D path instead of being throttled by per-frame uncached copies. On the final clean LTO core a 3 s Vulkan recording captured 172 frames at 60 fps (2.867 s H.264 with audio) and the full-pixel hidden sink kept up without readback stalls. Final gates recorded below.
- Evidence:
  - `XGRID_TRACE_PRESENT=1` timing around `VkCaptureAcquire()` reported `map=2 color=3 copy=362437 unmap=4` microseconds for 1280x960, and the record worker completed one frame every ~400 ms (125 frames in 51 s, ~2.4 fps). `vulkaninfo` shows NVIDIA memory type 2 = `0x6` (`HOST_VISIBLE|HOST_COHERENT`) and type 3 = `0xe` (also `HOST_CACHED`).

## P3-7 Recording capture failure spun the render loop

- [x] Advance the recording/replay schedule when a due frame cannot start a capture instead of keeping the presentation loop forced on duplicate frames.
- Result:
  - Added `xgrid_record_skip_frame()` to the core recorder API (MP4 and AVI backends). When `xgrid_record_wants_frame()` is due but `xgrid_frame_sink_capture()` returns false (for example every readback slot is busy), `gl_render_frame()` calls it so `live.last_pts`/`replay.last_pts` advance by one interval and `xgrid_record_wants_frame()` stops forcing immediate duplicate presentations.
  - Recorded upstream edit `core/xemu-patches/0231-ui-recording-capture-skip.patch`, updated `docs/development/core.md`, `docs/reference/architecture.md`, `core/xgrid-core/README.md`, and added the `/xgrid/record/skip` unit test in `core/tests/unit/test-xgrid-record.c`.
  - Validation: before the fix, a short Vulkan recording run forced `gl_render_frame()` ~4,700 times/s while slots were busy (`[trace] render_calls=4705`); after the fix the same 3 s recording produced 174 frames with worker releases evenly spaced ~16.5 ms and no duplicate-presentation storm; the final clean LTO core recorded 172 frames in 2.87 s at 60 fps and the `/xgrid/record/skip` test passed in both the AVI and MP4 recorder test binaries. Final gates recorded below.
- Evidence:
  - During capture-slot saturation `xgrid_frame_sink_capture()` failed without calling `xgrid_record_add_capture()`, so the recorder's `last_pts` never advanced; `xemu_lifecycle_run()` kept `forced=true` and presented duplicate frames continuously, starving the readback/encode worker behind a flooded present queue.


## P3-8 4x4 Evo 2 Vulkan-only glitch and stutter verification

- [x] Recheck normal-window presentation pacing for Vulkan against OpenGL after the orientation and readback fixes, and confirm the reported upside-down flicker is gone.
- Result:
  - Hidden display-sink captures through boot, intro, menus, race loading and racing showed upright frames throughout; the full-rate capture path is no longer throttled by uncached readback copies.
  - A 95 s normal-window run (`XGRID_INPUT_SHM` input, no display sink/recording) measured 4x4 Evo 2 race frame times from `STATS`: Vulkan p50 11.6 ms, p95 14.9 ms, p99 15.9 ms (p99 95th sample 19.0 ms) versus OpenGL p50 8.5 ms, p95 13.8 ms, p99 16.3 ms over seconds 72-94. Both renderers show the same one-time race-loading gap (~1.5-2.6 s) and stable ~60+ fps racing afterward; no sustained Vulkan-only stutter pile-up remained.
  - Earlier `cur-full`/`play-vk` comparisons showed the pre-fix Vulkan path flipping the same VGA frames and alternating 640x480 and 1280x960 copies; after the fix both the 1280x960 mailbox frames and the 640x480 VGA fallback frames present upright. A final 75 s hidden Vulkan run presented the title's 2D and 3D scanout sources upright when they alternated during the intro, and a `hello.iso` capture showed 640x480 VGA text upright (`Hello nxdk!`).
  - Final gates (clean LTO Windows x64 core built by `scripts/build-native-xemu.ps1`, 27.6 MB): `scripts/native-test.ps1` PASS (30/30 unit including `/xgrid/record/skip` in both recorder binaries, 14/14 Xbox), solution Release build 0 warnings/0 errors, full `dotnet test` PASS (all suites, 1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate 0 new findings, localization audit, dependency manifest, tree provenance (144 changed upstream files recorded), host-include boundary and scanner test, port manifest, native warning check, native-format check, `scripts/core-smoke.ps1` PASS, `scripts/headless-check.ps1` PASS (4779 frames in 31.33 s), `scripts/render-parity-check.ps1 -BootSeconds 15 -SkipAnchors` PASS (`EC7517F2...`, GL/Vulkan byte-identical), `scripts/save-state-check.ps1` PASS (slot `xgrid-slot-586F7645-1`), `scripts/recording-audio-check.ps1 -Renderer VULKAN` and `OPENGL` PASS (NVENC H.264 + 48 kHz stereo PCM, 0 ms offset/drift), `scripts/core-benchmark.ps1 -Disc data/test-samples/corpus/xgu-distance_fog_ffp.iso -GuestFrames 300 -Runs 1 -Baseline benchmarks/core-benchmark/win-x64.json` PASS (p50 16.60 ms, p99 20.64 ms, 48 fps 1% low, 138 fps), and the final 75 s hidden Vulkan 4x4 Evo 2 run PASS (6942 updates, upright snapshots, no assertion failures).
- Evidence:
  - Normal-window 95 s `win-vk` and `win-gl` runs on the same input schedule and 640x480 window; stats rows parsed with the `XGridCoreStatsEx` v9 layout (p50/p95/p99 over the trailing 300 guest frames).
  - After the cached-readback change, the full-pixel hidden sink recorded 4x4 Evo 2 race at a median 11.3 ms presentation interval (p95 20.3 ms, p99 23.6 ms) with no flipped frames; before it, the sink itself blocked ~30 ms per frame on the write-combined readback mapping.



## P3-9 Expected Auto renderer resolution reported as bug warnings

- [x] Stop reporting the normal Auto-to-OpenGL resolution as an unavailable-renderer warning and bug report.
- Result:
  - Added `RendererChoices.ResolutionNotice()` and `IsResolutionWarning()` so Auto on a build without Vulkan explains itself as an informational notice with `reportBug: false`, while an explicitly configured renderer that the build lacks remains a warning with `reportBug: false`.
  - Both `RefreshCoreCapabilities()` and `StartCore()` now use those helpers. The old messages ("AUTO is not compiled into this emulator build; ...") and their default bug-report routing are gone, so launches on OpenGL-only builds (for example macOS) no longer create reports 71324-71334.
  - Added `RendererChoicesTests.ResolutionNotice_ExplainsOnlyRealFallbacks` covering the no-Vulkan Auto notice, failed-Vulkan Auto notice, explicit unavailable renderer and warning-severity classification.
  - Validation: targeted `dotnet test` for `RendererChoicesTests` and `SettingsStartupTests` passed (7/7); full gates recorded below.
- Evidence:
  - Bug reports 71324-71334 (11 reports, XGrid 0.8.1 macOS Arm64) all recorded "AUTO is not compiled into this emulator build; OPENGL is used." or "...; starting with OPENGL." from those two `AddLog(LogLevel.Warning, ...)` calls.
  - `RendererChoices.Hint()` already described Auto without Vulkan as OpenGL use, confirming this is expected behavior rather than a failure.


## P3-10 Vulkan display image ownership races and accidental upside-down frames

- [x] Stop the Vulkan display sync from publishing stale display images, racing an asynchronous VGA upload, or letting the presenter keep a cached view across display-image recreation.
- Result:
  - `pgraph_vk_render_display()` now returns whether it actually rendered a 3D surface. `pgraph_vk_sync()` aborts the mailbox publish without a fresh rendered display image, and aborts before touching the display image while `vga_pending_slot >= 0` (the VGA path drops `pgraph.lock` during pixel conversion).
  - The Vulkan presenter's cached `display_view` is released before the display image is destroyed, preventing stale view/image-handle reuse when the title alternates VGA and 3D scanout sizes under load. This removes the intermittent corrupt/dropped frames seen while the 640x480 and 1280x960 display paths alternate.
  - Recorded upstream edit `core/xemu-patches/0232-nv2a-vk-display-sync-integrity.patch` and updated `docs/reference/upstream-differences.md`, `docs/development/core.md` and `core/xgrid-core/README.md`.
  - Validation: final clean LTO Windows x64 core built with `scripts/build-native-xemu.ps1` (27.6 MB; renderers OPENGL, VULKAN, NULL) passed `scripts/native-test.ps1` (30/30 unit, 14/14 Xbox). A 75 s hidden Vulkan display-sink run through boot, intro, menus and race published 3764 updates / 148 snapshots across the 640x480 VGA/menu and 1280x960 3D/race transitions with upright frames and no assertions or crashes; the clean release build also passed solution Release build (0 warnings/errors), full `dotnet test` (1197 frontend tests), `dotnet format --verify-no-changes`, `scripts/core-smoke.ps1`, `scripts/headless-check.ps1 -Seconds 20` (3009 frames), `scripts/render-parity-check.ps1 -BootSeconds 15 -SkipAnchors` (GL/VK byte-identical `EC7517F2...`), `scripts/recording-audio-check.ps1 -Renderer VULKAN` and `OPENGL` (NVENC H.264 + 48 kHz stereo PCM, 0 ms offset/drift), `scripts/save-state-check.ps1` (slot `xgrid-slot-586F7645-1`), `scripts/core-benchmark.ps1 -Disc data/test-samples/corpus/xgu-distance_fog_ffp.iso -GuestFrames 300 -Runs 1 -Baseline benchmarks/core-benchmark/win-x64.json` (p50 16.74 ms, p99 19.95 ms, 1% low 50 fps), provenance/host/native-warning/localization/port checks, and `jb inspectcode` gate (0 new findings).
- Evidence:
  - `XGRID_TRACE_PRESENT=1` under host load showed `render_display ... surf=NULL` followed by `vksync vga_valid=0 dims=1280x960`, publishing the previous image while the guest scanout was on the other buffer; `vga_pending_slot` uploads release `pgraph.lock` during conversion, allowing display commands from two slots to write the same image.
  - 4x4 Evo 2 alternates 640x480 VGA/2D frames and 1280x960 3D frames during boot/intro under CPU load; display image recreation on every switch left the presenter's cached `VkImageView` pointing at the destroyed image until the next present.


## P3-11 Remaining XGrid bug-report triage

- [x] Verify every unresolved XGrid report in the bug-report API against current master and record the outcome.
- Result:
  - `71319` ("Scan failed: The CancellationTokenSource has been disposed.") was already fixed by `b4d7cf4c` (`fix(library): keep scan cancellation alive until its task finishes`); each scan, cover refresh, search debounce and icon-save operation now owns its cancellation source and disposes it in its own continuation. The full frontend test suite passes; no further code change was required.
  - `71324`-`71334` (11 macOS Auto renderer warnings) are fixed by `1616c799`, which logs the expected Auto-to-OpenGL choice as informational without filing a bug report.
  - `71384` ("The emulator exited unexpectedly (code -1).", uptime 0.1 s, no core diagnostics) was a one-off launch that terminated before core initialization with no core output or crash dump during concurrent local debug/build activity. The same configuration relaunched normally four seconds later, and the current clean core passes smoke, headless, save-state and benchmark runs. No product defect was reproducible.
  - `71385` (access violation `0xc0000005` during OpenGL early context initialization in a local save-state run) was a one-off graphics-driver/startup fault: the same save-state test passed on the immediate retry, and 40 concurrent OpenGL startup launches plus 23 concurrent mixed OpenGL/Vulkan launches reaching machine ready produced no crash. No reproducible product defect was found.
  - Resolution notes recorded in the XGrid bug-report API for `71319`, `71324`-`71334`, `71384` and `71385`.


## P3-12 Linux release glibc and RDMA runtime compatibility

- [x] Stop Linux release cores from being built on a newer glibc than the documented baseline and from linking QEMU RDMA libraries the Xbox core does not use.
- Result:
  - Pin the Linux x64 core and AppImage jobs in `native-media.yml` (and the x64 AppImage smoke test in `release.yml`) to `ubuntu-22.04`, matching the documented Ubuntu 22.04 build baseline (glibc 2.35); Linux ARM64 keeps the Ubuntu 24.04 runner (glibc 2.39).
  - Pass `-Drdma=disabled` in `scripts/build-native-xemu.sh`, `scripts/build-native-xemu.ps1` and `scripts/build-native-xemu-macos.sh` so QEMU's optional RDMA migration support never links `libibverbs`/`librdmacm` into the core. Add a `readelf -d` gate in `core-linux` that fails if either library remains a `NEEDED` dependency.
  - Include the runner OS release (`$ID$VERSION_ID` from `/etc/os-release`) in the SDL3 cache key in `.github/actions/linux-core-deps/action.yml`, so an SDL3 build cached from a newer Ubuntu runner can never be linked into the older glibc baseline.
  - Updated `docs/getting-started/installation.md`, `docs/getting-started/requirements.md`, `docs/development/building.md`, `docs/development/releasing.md`, `docs/development/release-checklist.md`, `wiki/Getting-Started.md` and `wiki/Release-Checklist.md` with the glibc baselines and RDMA-free core contract.
  - Validation: solution restore/build (0 warnings, 0 errors), full `dotnet test` (all suites passed, including 1197 frontend tests), `dotnet format --verify-no-changes`, `jb inspectcode` gate (0 new findings), `bash -n` on both Linux/macOS build scripts, and YAML parse of the updated workflow/action files.
- Evidence:
  - Reports `71414`-`71427` (14 reports, XGrid 0.8.1 Linux x64 on Parrot Security 7.5) failed at startup with `GLIBC_2.42`/`GLIBC_2.43` symbol errors from the bundled glibc, SDL3 and GLib libraries, or with `libibverbs.so.1: cannot open shared object file`.
  - `native-media.yml` ran `core-linux` and `appimage` for `linux-x64` on `ubuntu-latest` (newer than the Ubuntu 22.04 baseline in `docs/development/building.md`), the SDL3 cache key omitted the runner OS release, and QEMU's `rdma` Meson option defaults to `auto` and detected the runner's `libibverbs`/`librdmacm`.
  - The other 15 reports from this pass are duplicates of already-fixed master behavior or an old release: `71387`-`71390`, `71392`, `71396`-`71401` (11 expected Auto-to-Vulkan/OpenGL notices fixed by `1616c799`), `71393` (version 0.2.0 firmware guidance; current shell routes it with `reportBug: false`), and `71394`, `71395`, `71413` ("Scan failed: The CancellationTokenSource has been disposed.", fixed by `b4d7cf4c`).

---

# Verified done / non-issues (do not regress)

- [x] Shell never receives, copies, filters or redraws the console picture; presentation stays core-owned.
- [x] OpenGL normal display path uses fences instead of flip-time `glFinish`; remaining `glFinish` calls are failure fallbacks.
- [x] Vulkan SPIR-V/pipeline cache writes are asynchronous.
- [x] Vulkan pipeline prewarm workers and hybrid interpreter async pipeline fallback exist.
- [x] Media decode block cache and sequential read-ahead worker exist for CHD/CCI/ZArchive.
- [x] Recording uses a bounded asynchronous encode queue and capture lease ring rather than blocking the render thread.
- [x] WASAPI low-latency path, event-gated refills, and underrun counters exist.
- [x] Counters-only headless display sink avoids pixel readback/copy and is the preferred benchmark path.
- [x] Auto frame-limit resolution, frame-skip pacing, and core-drawn overlays are already in place.
- [x] `pgraph_vk_check_memory_budget()` is currently compiled empty; no hidden hot-path budget work there.
- [x] Vulkan debug markers are gated behind validation-layer debug support, not enabled on normal path.
- [x] Recording/replay capture path avoids copying pixels on the render thread; headless/shell pixel copy paths are not hot paths when counters-only or normal window presentation is used.

---

# Execution order for maximum performance

- [x] 1. P0-1 Vulkan `FLIP_STALL` async frame boundary.
- [x] 2. P0-2 Vulkan auxiliary command buffer ring/batching (remove `vkQueueWaitIdle`).
- [x] 3. P0-3 Presenter fence wait overlap / descriptor double-buffering.
- [x] 4. P0-4 Vulkan display handoff double-buffering/timeline sync.
- [x] 5. P0-5 Vulkan eager buffer memory reduction.
- [x] 6. P0-6 Shader/resource pool lazy sizing.
- [x] 7. P0-7 PVIDEO overlay dirty tracking.
- [x] 8. P0-8 Vulkan VGA conversion reuse/async/dirty tracking.
- [x] 9. P0-9 Unlimited duplicate-frame presentation gating.
- [x] 10. P0-10 OpenGL shader compile/cache worker redesign.
- [x] 11. P1-1..P1-10 steady-state stalls and per-draw CPU reductions in measured order.
- [x] 12. P1-11..P1-14 state/context/temporary buffer tuning.
- [x] 13. P2-1..P2-6 media, build profile and low-priority tuning.
- [x] 14. Final full benchmark matrix: OpenGL and Vulkan, 1x and higher scale, still-scene, boot/headless, recording, save-state, CHD/CCI/ZArchive, Windows x64 target.
  - Result (Windows x64, final LTO + release QOM-cast build): headless 300-guest-frame `xgu-distance_fog_ffp` results all `result=0` for OpenGL 1x/4x and Vulkan 1x/4x (clean OpenGL 1x rerun: fps 51.62, p50 16.65 ms, p95 19.44 ms, p99 35.52 ms, 1% low 28 fps, first frame 0.71 s; OpenGL 4x: p50 17.86 ms, p95 36.83 ms, p99 60.04 ms, 1% low 17 fps, first frame 1.22 s; Vulkan 1x: p50 16.91 ms, p95 22.42 ms, p99 29.50 ms, 1% low 34 fps, first frame 4.42 s; Vulkan 4x: p50 17.02 ms, p95 30.69 ms, p99 37.73 ms, 1% low 27 fps, first frame 0.64 s; host load varied).
  - Still-scene: `scripts/render-parity-check.ps1` passed byte-identical (`EC7517F2...`) for GL/VK snapshot before/after load and cross-renderer captures. Headless boot: `scripts/headless-check.ps1` PASS. Recording: `scripts/recording-audio-check.ps1` PASS on OpenGL and Vulkan (NVENC H.264 + 48 kHz stereo PCM, 0 ms start offset/end drift, screenshot non-empty). Save-state: `scripts/save-state-check.ps1` PASS (F6 save/F7 load, rendered before/after-load screenshots, per-title slot `xgrid-slot-FFFF0002-1`; updated its legacy slot-name match to accept per-title names). Disc drivers: generated CCI from the xgu ISO passed `scripts/chd-boot-check.ps1` (non-blank 960x540 frame), 4x4 Evo 2 CHD passed `chd-boot-check.ps1`, and ZArchive tree/entry samples (`hello.zar`, `hello-entry.zar`) passed headless boot with 437/439 published frames.
- [x] 15. Run all gates, update docs/wiki/release notes as needed, push all branches/tags, verify `scripts/git-audit.ps1` → `CLEAN`.
  - Result: final Windows x64 release core built with `scripts/build-native-xemu.ps1` (LTO, `qom_cast_debug=false`, 27.6 MB); `scripts/native-test.ps1` passed 30/30 unit and 14/14 Xbox tests, `scripts/core-smoke.ps1` PASS, solution build 0 warnings/0 errors, full `dotnet test` all green (1196 frontend tests), `dotnet format --verify-no-changes`, InspectCode gate 0 new findings, localization audit, host-include/test, provenance check (144 changed upstream files recorded), port-manifest, native-format and shell/PowerShell syntax checks passed; developer/user/architecture docs updated, no wiki/release-note behavior change was needed beyond the existing docs, all commits pushed (`--all` and `--tags`) and `scripts/git-audit.ps1` reports `CLEAN`.
