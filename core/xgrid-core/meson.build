# XGrid additions to the xemu core.
#
# Included from the xemu tree with `subdir('../xgrid-core')` after the block
# subsystem and the zlib/zstd dependencies exist. Everything here is ours and is
# tracked in this repository; the xemu baseline stays untouched except for the
# patch set in core/xemu-patches/.

libchdr_sources = files(
  'thirdparty/libchdr/src/libchdr_bitstream.c',
  'thirdparty/libchdr/src/libchdr_cdrom.c',
  'thirdparty/libchdr/src/libchdr_chd.c',
  'thirdparty/libchdr/src/libchdr_codec_cdfl.c',
  'thirdparty/libchdr/src/libchdr_codec_cdlz.c',
  'thirdparty/libchdr/src/libchdr_codec_cdzl.c',
  'thirdparty/libchdr/src/libchdr_codec_cdzs.c',
  'thirdparty/libchdr/src/libchdr_codec_flac.c',
  'thirdparty/libchdr/src/libchdr_codec_huff.c',
  'thirdparty/libchdr/src/libchdr_codec_lzma.c',
  'thirdparty/libchdr/src/libchdr_codec_zlib.c',
  'thirdparty/libchdr/src/libchdr_codec_zstd.c',
  'thirdparty/libchdr/src/libchdr_flac.c',
  'thirdparty/libchdr/src/libchdr_huffman.c',
  'thirdparty/libchdr/deps/lzma-25.01/src/LzmaDec.c',
)

libchdr_include = include_directories(
  'thirdparty/libchdr/include',
  'thirdparty/libchdr/src',
  'thirdparty/libchdr/deps/lzma-25.01/include',
)

# zlib and zstd come from the host (the same libraries QEMU already links);
# LZMA is the small vendor decoder shipped with libchdr.
libchdr = static_library('xgrid_libchdr', libchdr_sources,
  include_directories: libchdr_include,
  c_args: ['-DCHDR_SYSTEM_ZLIB', '-DCHDR_SYSTEM_ZSTD'],
)

# libCCI is vendored under thirdparty/ and uses the host LZ4 rather than its
# git submodule, so the build never fetches the network.
liblz4 = dependency('liblz4', required: true)
libcci_include = include_directories('thirdparty/libcci/include')
libcci = static_library('xgrid_libcci',
  files(
    'thirdparty/libcci/src/cci_reader.c',
    'thirdparty/libcci/src/cci_volume.c',
    'thirdparty/libcci/src/cci_file.c',
    'thirdparty/libcci/src/cci_writer.c',
  ),
  include_directories: libcci_include,
  dependencies: [liblz4],
)

xgrid_core_dep = declare_dependency(
  link_with: [libchdr, libcci],
  include_directories: [libchdr_include, libcci_include],
  dependencies: [zlib, zstd, liblz4],
)

# miniz's ZIP reader for Chihiro source archives. Windows already links QEMU's
# util/miniz object into qemuutil; use that header/library so only one miniz ABI
# exists in the binary. Other hosts use the vendored libchdr miniz tree.
if host_os == 'windows'
  xgrid_miniz_dep = declare_dependency(
    include_directories: include_directories('../util/miniz'),
  )
else
  miniz_include = include_directories('thirdparty/libchdr/deps/miniz-3.1.2')
  libminiz = static_library(
    'xgrid_miniz',
    files('thirdparty/libchdr/deps/miniz-3.1.2/miniz.c'),
    include_directories: miniz_include,
    c_args: ['-DMINIZ_NO_ZLIB_COMPATIBLE_NAMES'],
  )
  xgrid_miniz_dep = declare_dependency(
    link_with: libminiz,
    include_directories: miniz_include,
  )
endif

# Versioned snapshot container: zlib payload compression and SHA-256 integrity
# shared by both cores' save-state stores.
xgrid_snapshot_format_lib = static_library('xgrid_snapshot_format',
  files('snapshot/xgrid-snapshot-format.c'),
  dependencies: [zlib],
)
xgrid_snapshot_format_dep = declare_dependency(
  link_with: xgrid_snapshot_format_lib,
  dependencies: [zlib],
)
system_ss.add(files('snapshot/xgrid-snapshot-channel.c'))
system_ss.add(xgrid_snapshot_format_dep)

block_ss.add(xgrid_core_dep)
block_ss.add(files('block/xgrid-decode-cache.c'))
block_ss.add(files('block/xgrid-iso.c'))
block_ss.add(files('block/xgrid-xdvdfs-image.c'))
block_ss.add(files('block/xgrid-mods.c'))
block_ss.add(files('block/xgrid-mod-image.c'))
block_ss.add(files('trainers/xgrid-trainers.c'))
block_ss.add(files('block/xgrid-hdd-patches.c'))
block_ss.add(files('block/xgrid-hdd-mods.c'))

# Active mod runtime state: disc refresh hint and title-update patches. These
# use the media readers and video timing, so they live in system_ss.
system_ss.add(files(
  'block/xgrid-mods-runtime.c',
  'block/xgrid-title-update.c',
))
block_ss.add(files('block/xgrid-zar-image.c'))
block_ss.add(files('block/xgrid-folder-image.c'))
block_ss.add(files('block/xgridcci.c'))
block_ss.add(files('block/xgridchd.c'))
block_ss.add(files('block/xgridiso.c'))
block_ss.add(files('block/xgridzar.c'))
block_ss.add(files('block/xgridfolder.c'))

# Optional CPU clock cap shared by the TCG budget and its unit tests.
system_ss.add(files('cpu/xgrid-cpu-pace.c'))

# Runtime settings resolver: launch > command > environment > TOML > default.
system_ss.add(files('settings/xgrid-settings.c'))

# Core identity and the one-machine-per-process policy.
system_ss.add(files('context/xgrid-context.c'))

# Ordered parse -> configure -> create -> run -> stop lifecycle.
system_ss.add(files('lifecycle/xgrid-lifecycle.c'))

# Host display sink (frames to a named shared section; no SDL presentation).
system_ss.add(files('display/xgrid-display.c'))

# Guest video timing helpers shared by the NV2A vblank pacing.
system_ss.add(files('display/xgrid-video-timing.c'))

# PVIDEO overlay register decoding shared by the GL and Vulkan display paths.
system_ss.add(files('display/xgrid-pvideo.c'))

# CRT beam simulator subframe scheduling for the Vulkan presenter.
system_ss.add(files('display/xgrid-subframe.c'))

# Host audio streams for the APU monitor and USB audio capture. The QEMU mixer
# and its device backends stay the emulated audio path.
system_ss.add(files(
  'audio/xgrid-host-audio.c',
  'audio/xgrid-host-audio-device.c',
  'audio/xgrid-xblc.c',
  'audio/xgrid-voice-list.c',
  'audio/xgrid-dsp-run.c',
))

# Shared OpenGL helpers: validated shader cache record encoding.
system_ss.add(files('gl/xgrid-shader-cache.c'))

# Renderer-neutral frame surface and the presentation sink contract.
system_ss.add(files(
  'display/xgrid-frame.c',
  'display/xgrid-frame-sink.c',
  'display/xgrid-frame-mailbox.c',
))

# Host input source (port 1 pad from the shell) and its recorder/replayer.
system_ss.add(files(
  'input/xgrid-input-state.c',
  'input/xgrid-input.c',
  'input/xgrid-input-latency.c',
  'input/xgrid-input-record.c',
  'input/xgrid-host-input.c',
))

# XID report builders (gamepad/wheel/light gun/Steel Battalion) and light-gun
# aim/reload state.
system_ss.add(files(
  'input/xgrid-xid.c',
  'input/xgrid-lightgun.c',
))

# Guest physical RAM access for trainers, achievements and save editors.
system_ss.add(files('memory/xgrid-memory.c'))

# Scripted community cheat VM and its per-frame core runtime.
system_ss.add(files(
  'cheats/xgrid-cheats.c',
  'cheats/xgrid-cheat-runtime.c',
))

# Media probe and browser: one XDVDFS/XBE identity parser over the disc block
# drivers plus the FATX memory-unit reader.
system_ss.add(files(
  'media/xgrid-media.c',
  'media/xgrid-media-path.c',
  'media/xgrid-media-cache.c',
  'media/xgrid-media-fatx.c',
  'media/xgrid-media-image.c',
  'media/xgrid-media-worker.c',
  'media/xgrid-media-service.c',
))
system_ss.add(files(
  'media/xgrid-dvd-auth.c',
  'media/xgrid-dvd-auth-core.c',
))

# Sega Chihiro direct source mount: decrypt a Redump cue/bin, CHD or ZIP into
# the DIMM buffer, or synthesize the FATX volume from an XBOXOG ISO.
system_ss.add(files('chihiro/xgrid-chihiro-disc.c'))
system_ss.add(xgrid_miniz_dep)

# Crash reports: a minidump on Windows, a backtrace and an OS core dump on
# POSIX. The handler lives in the core because only the crashing process can
# describe its own exit.
system_ss.add(files('diagnostics/xgrid-crash.c'))
# One JSON snapshot for host bug reports: identity, host and renderer strings,
# recent structured logs and the newest crash report.
system_ss.add(files('diagnostics/xgrid-diagnostics.c'))
# Opt-in RenderDoc capture policy and frame-boundary schedule.
system_ss.add(files('diagnostics/xgrid-renderdoc.c'))
# Bounded sample history for the core-drawn overlay graphs and one process
# CPU/thread sample for the overlay's host line.
system_ss.add(files(
  'diagnostics/xgrid-graphs.c',
  'diagnostics/xgrid-host-usage.c',
  'diagnostics/xgrid-stats-overlay.c',
))
if host_os == 'windows'
  system_ss.add(declare_dependency(link_args: ['-ldbghelp']))
endif

# Xbox memory units (XMU): attach/detach and the shell's attachment table.
system_ss.add(files('xmu/xgrid-xmu.c'))

# Core-side video recorder. Builds with x264 write H.264 in MP4; otherwise the
# core falls back to MJPEG AVI so recording keeps working on hosts without the
# encoder. The shared queue moves encoding and container writes to one worker
# thread.
system_ss.add(files('record/xgrid-record-queue.c'))
# Encoder selection names are shared by the control parser even when x264 is
# absent and recording falls back to MJPEG AVI.
system_ss.add(files('record/xgrid-record-encoder-names.c'))
# Vendored stb image helpers: PNG decode for texture packs and PNG/JPEG encode
# for texture dumps and the AVI fallback recorder.
stb_image_include = include_directories('thirdparty/stb_image')
stb_image_write_include = include_directories('thirdparty/stb_image_write')
libstb_image = static_library(
  'xgrid_stb_image',
  files('textures/stb_image_impl.c'),
  include_directories: stb_image_include,
  c_args: ['-Wno-missing-prototypes', '-Wno-unused-function',
           '-Wno-unused-but-set-variable'],
)
libstb_image_write = static_library(
  'xgrid_stb_image_write',
  files('record/stb_image_write_impl.c'),
  include_directories: stb_image_write_include,
  # The single header exposes a few non-static helpers without prototypes;
  # they are vendored as-is, so silence that one QEMU warning there.
  c_args: ['-Wno-missing-prototypes'],
)
xgrid_texture_packs_dep = declare_dependency(
  include_directories: [stb_image_include, stb_image_write_include],
  link_with: [libstb_image, libstb_image_write],
)
system_ss.add(files('textures/xgrid-texture-packs.c'))
system_ss.add(xgrid_texture_packs_dep)
x264 = dependency('x264', required: false)
if x264.found()
  system_ss.add(files(
    'record/xgrid-mp4.c',
    'record/xgrid-record-mp4.c',
    'record/xgrid-dynlib.c',
    'record/xgrid-record-encoder.c',
    'record/xgrid-record-x264.c',
    'record/xgrid-record-nvenc.c',
    'record/xgrid-record-amf.c',
    'record/xgrid-record-qsv.c',
    'record/xgrid-record-videotoolbox.c',
  ))
  system_ss.add(x264)
  if host_machine.system() == 'darwin'
    system_ss.add(dependency('appleframeworks', modules: [
      'VideoToolbox', 'CoreMedia', 'CoreVideo', 'CoreFoundation',
    ]))
  endif
  message('XGrid recording: MP4 (x264 @ ' + x264.version() + ')')
else
  system_ss.add(files('record/xgrid-record-avi.c'))
  message('XGrid recording: MJPEG AVI (x264 not found)')
endif

# Core operations behind the command handlers: playback, save states, disc
# changes, memory units, host audio and statistics. There are no exported
# entry points; the loopback channel and HTTP listener share the dispatcher.
system_ss.add(files('abi/xgrid-core.c'))

# One command dispatcher shared by every host transport.
system_ss.add(files('command/xgrid-command.c', 'command/xgrid-commands.c'))

# One event ring for logs, state and renderer notices.
system_ss.add(files('events/xgrid-events.c'))

# A loopback control channel for the separate-process host. It calls the same
# ABI as the in-process shell so pause/step, snapshots and disc changes keep
# one implementation.
system_ss.add(files('control/xgrid-control.c', 'control/xgrid-control-parse.c',
                     'control/xgrid-http.c'))
