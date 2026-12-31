
testblock = declare_dependency(dependencies: [block], sources: 'iothread.c')

tests = {
  'check-block-qdict': [],
  'check-qdict': [],
  'check-qnum': [],
  'check-qstring': [],
  'check-qlist': [],
  'check-qnull': [],
  'check-qobject': [],
  'check-qjson': [],
  'check-qlit': [],
  'test-error-report': [],
  'test-qobject-output-visitor': [testqapi],
  'test-clone-visitor': [testqapi],
  'test-qobject-input-visitor': [testqapi],
  'test-forward-visitor': [testqapi],
  'test-string-input-visitor': [testqapi],
  'test-string-output-visitor': [testqapi],
  'test-visitor-serialization': [testqapi],
  'test-bitmap': [],
  'test-resv-mem': [],
  # all code tested by test-x86-topo is inside topology.h
  'test-x86-topo': [],
  'test-cutils': [],
  'test-div128': [],
  'test-shift128': [],
  'test-mul64': [],
  # all code tested by test-int128 is inside int128.h
  'test-int128': [],
  'rcutorture': [],
  'test-rcu-list': [],
  'test-rcu-simpleq': [],
  'test-rcu-tailq': [],
  'test-rcu-slist': [],
  'test-qdist': [],
  'test-qht': [],
  'test-qtree': [],
  'test-bitops': [],
  'test-bitcnt': [],
  'test-qgraph': ['../qtest/libqos/qgraph.c'],
  'check-qom-interface': [qom],
  'check-qom-proplist': [qom],
  'test-qemu-opts': [],
  'test-keyval': [testqapi],
  'test-logging': [],
  'test-qapi-util': [],
  'test-interval-tree': [],
  'test-fifo': [],
  'test-xgrid-control-parse': [
    '../../xgrid-core/control/xgrid-control-parse.c',
    '../../xgrid-core/record/xgrid-record-encoder-names.c',
  ],
  'test-xgrid-command': [
    '../../xgrid-core/command/xgrid-command.c',
    '../../xgrid-core/context/xgrid-context.c',
    '../../xgrid-core/display/xgrid-display.c',
    '../../xgrid-core/display/xgrid-frame.c',
    '../../xgrid-core/events/xgrid-events.c',
    '../../xgrid-core/input/xgrid-input-state.c',
    '../../xgrid-core/settings/xgrid-settings.c',
  ],
  'test-xgrid-context': [
    '../../xgrid-core/context/xgrid-context.c',
    '../../xgrid-core/command/xgrid-command.c',
    '../../xgrid-core/display/xgrid-display.c',
    '../../xgrid-core/display/xgrid-frame.c',
    '../../xgrid-core/events/xgrid-events.c',
    '../../xgrid-core/input/xgrid-input-state.c',
    '../../xgrid-core/settings/xgrid-settings.c',
  ],
  'test-xgrid-events': ['../../xgrid-core/events/xgrid-events.c'],
  'test-xgrid-diagnostics': [
    '../../xgrid-core/diagnostics/xgrid-diagnostics.c',
    '../../xgrid-core/events/xgrid-events.c',
  ],
  'test-xgrid-graphs': ['../../xgrid-core/diagnostics/xgrid-graphs.c'],
  'test-xgrid-stats-overlay': [
    '../../xgrid-core/diagnostics/xgrid-stats-overlay.c',
  ],
  'test-xgrid-renderdoc': [
    '../../xgrid-core/diagnostics/xgrid-renderdoc.c',
  ],
  'test-xgrid-speed': [],
  'test-xgrid-mailbox': ['../../xgrid-core/display/xgrid-frame-mailbox.c'],
  'test-xgrid-frame': [
    '../../xgrid-core/display/xgrid-frame.c',
    '../../xgrid-core/display/xgrid-frame-sink.c',
  ],
  'test-xgrid-host-input': [
    '../../xgrid-core/input/xgrid-host-input.c',
  ],
  'test-xgrid-input-latency': [
    '../../xgrid-core/input/xgrid-input-latency.c',
  ],
  'test-xgrid-cpu-pace': [
    '../../xgrid-core/cpu/xgrid-cpu-pace.c',
  ],
  'test-xgrid-snapshot': [
    xgrid_snapshot_format_dep,
  ],
  'test-xgrid-xid': [
    '../../xgrid-core/input/xgrid-xid.c',
  ],
  'test-xgrid-lightgun': [
    '../../xgrid-core/input/xgrid-lightgun.c',
  ],
  'test-xgrid-lifecycle': [
    '../../xgrid-core/lifecycle/xgrid-lifecycle.c',
    '../../xgrid-core/events/xgrid-events.c',
  ],
  'test-xgrid-media-cache': [
    '../../xgrid-core/media/xgrid-media-cache.c',
  ],
  'test-xgrid-decode-cache': [
    '../../xgrid-core/block/xgrid-decode-cache.c',
  ],
  'test-xgrid-cheats': [
    '../../xgrid-core/cheats/xgrid-cheats.c',
  ],
  'test-xgrid-mods': [
    '../../xgrid-core/block/xgrid-mods.c',
    '../../xgrid-core/block/xgrid-mod-image.c',
    '../../xgrid-core/block/xgrid-xdvdfs-image.c',
    '../../xgrid-core/block/xgrid-hdd-patches.c',
    '../../xgrid-core/block/xgrid-title-update.c',
    '../../xgrid-core/media/xgrid-media.c',
    '../../xgrid-core/media/xgrid-media-fatx.c',
    '../../xgrid-core/trainers/xgrid-trainers.c',
    xgrid_core_dep,
  ],
  'test-xgrid-trainers': [
    '../../xgrid-core/trainers/xgrid-trainers.c',
  ],
  'test-xgrid-texture-packs': [
    '../../xgrid-core/textures/xgrid-texture-packs.c',
    xgrid_texture_packs_dep,
  ],
  'test-xgrid-chihiro-disc': [
    '../../xgrid-core/chihiro/xgrid-chihiro-disc.c',
    '../../xgrid-core/block/xgrid-iso.c',
    '../../hw/xbox/chihiro/chihiro-des.c',
    xgrid_core_dep,
    xgrid_miniz_dep,
  ],
  'test-xgrid-hdd-mods': [
    testblock,
  ],
  'test-xgrid-dvd-auth': [
    '../../xgrid-core/media/xgrid-dvd-auth.c',
  ],
  'test-xgrid-eeprom': [
    '../../hw/xbox/eeprom_generation.c',
  ],
  'test-xgrid-video-timing': [
    '../../xgrid-core/display/xgrid-video-timing.c',
  ],
  'test-xgrid-subframe': [
    '../../xgrid-core/display/xgrid-subframe.c',
  ],
  'test-xgrid-pvideo': [
    '../../xgrid-core/display/xgrid-pvideo.c',
  ],
  'test-xgrid-p3-approx': [],
  'test-xgrid-settings': [
    '../../xgrid-core/settings/xgrid-settings.c',
    '../../xgrid-core/events/xgrid-events.c',
  ],
  'test-xgrid-shaders': [
    '../../hw/xbox/nv2a/pgraph/glsl/common.c',
    '../../hw/xbox/nv2a/pgraph/glsl/geom.c',
    '../../hw/xbox/nv2a/pgraph/glsl/psh.c',
    '../../hw/xbox/nv2a/pgraph/glsl/vsh-ff.c',
    '../../hw/xbox/nv2a/pgraph/glsl/vsh-prog.c',
    '../../hw/xbox/nv2a/pgraph/glsl/vsh.c',
  ],
  'test-xgrid-shader-cache': [
    '../../xgrid-core/gl/xgrid-shader-cache.c',
  ],
  'test-xgrid-pgraph': [],
  'test-xgrid-vk-overrides': [
    '../../hw/xbox/nv2a/pgraph/vk/overrides.c',
  ],
  'test-xgrid-xblc': [
    '../../xgrid-core/audio/xgrid-xblc.c',
  ],
  'test-xgrid-voice-list': [
    '../../xgrid-core/audio/xgrid-voice-list.c',
  ],
  'test-xgrid-dsp-run': [
    '../../xgrid-core/audio/xgrid-dsp-run.c',
  ],
  'test-xgrid-mixeng': [
    '../../audio/mixeng.c',
  ],
}

if have_system or have_tools
  tests += {
    'test-qmp-event': [testqapi],
  }

  if seccomp.found()
    tests += {'test-seccomp': ['../../system/qemu-seccomp.c', seccomp]}
  endif
endif

if have_block
  tests += {
    'test-coroutine': [testblock],
    'test-aio': [testblock],
    'test-aio-multithread': [testblock],
    'test-throttle': [testblock],
    'test-thread-pool': [testblock],
    'test-hbitmap': [testblock],
    'test-bdrv-drain': [testblock],
    'test-bdrv-graph-mod': [testblock],
    'test-blockjob': [testblock],
    'test-blockjob-txn': [testblock],
    'test-block-backend': [testblock],
    'test-block-iothread': [testblock],
    'test-write-threshold': [testblock],
    'test-xgrid-media': [
      '../../xgrid-core/media/xgrid-media.c',
      '../../xgrid-core/media/xgrid-media-path.c',
      '../../xgrid-core/media/xgrid-media-fatx.c',
      '../../xgrid-core/media/xgrid-media-image.c',
      xgrid_core_dep,
      testblock,
    ],
    'test-xgrid-folder': [
      '../../xgrid-core/media/xgrid-media.c',
      '../../xgrid-core/media/xgrid-media-path.c',
      '../../xgrid-core/media/xgrid-media-fatx.c',
      '../../xgrid-core/media/xgrid-media-image.c',
      xgrid_core_dep,
      testblock,
    ],
    'test-xgrid-media-worker': [
      '../../xgrid-core/media/xgrid-media.c',
      '../../xgrid-core/media/xgrid-media-path.c',
      '../../xgrid-core/media/xgrid-media-fatx.c',
      '../../xgrid-core/media/xgrid-media-image.c',
      '../../xgrid-core/media/xgrid-media-worker.c',
      '../../xgrid-core/events/xgrid-events.c',
      xgrid_core_dep,
      testblock,
    ],
    'test-xgrid-fuzz': [
      '../../xgrid-core/media/xgrid-media.c',
      '../../xgrid-core/media/xgrid-media-path.c',
      '../../xgrid-core/media/xgrid-media-fatx.c',
      '../../xgrid-core/media/xgrid-media-image.c',
      xgrid_core_dep,
      testblock,
    ],
    'test-xgrid-fuzz-block': [
      '../../xgrid-core/media/xgrid-media.c',
      '../../xgrid-core/media/xgrid-media-path.c',
      '../../xgrid-core/media/xgrid-media-fatx.c',
      '../../xgrid-core/media/xgrid-media-image.c',
      '../../xgrid-core/block/xgridzar.c',
      '../../xgrid-core/block/xgridchd.c',
      '../../xgrid-core/block/xgridcci.c',
      '../../xgrid-core/block/xgridiso.c',
      xgrid_core_dep,
      testblock,
    ],
    'test-crypto-hash': [crypto],
    'test-crypto-hmac': [crypto],
    'test-crypto-cipher': [crypto],
    'test-crypto-akcipher': [crypto],
    'test-crypto-secret': [crypto, keyutils],
    'test-crypto-der': [crypto],
    'test-authz-simple': [authz],
    'test-authz-list': [authz],
    'test-authz-listfile': [authz],
    'test-io-task': [testblock],
    'test-io-channel-socket': ['socket-helpers.c', 'io-channel-helpers.c', io],
    'test-io-channel-file': ['io-channel-helpers.c', io],
    'test-io-channel-command': ['io-channel-helpers.c', io],
    'test-io-channel-buffer': ['io-channel-helpers.c', io],
    'test-io-channel-null': [io],
    'test-crypto-ivgen': [io],
    'test-crypto-afsplit': [io],
    'test-crypto-block': [io],
    'test-timed-average': [],
    'test-uuid': [],
  }
  if gnutls.found() and \
     tasn1.found() and \
     host_os != 'windows'
    tests += {
      'test-crypto-tlscredsx509': ['crypto-tls-x509-helpers.c',
                                   tasn1, crypto, gnutls],
      'test-crypto-tlssession': ['crypto-tls-x509-helpers.c', 'crypto-tls-psk-helpers.c',
                                 tasn1, crypto, gnutls],
      'test-io-channel-tls': ['io-channel-helpers.c', 'crypto-tls-x509-helpers.c',
                              tasn1, io, crypto, gnutls]}
  endif
  if pam.found()
    tests += {'test-authz-pam': [authz]}
  endif
  if host_os != 'windows'
    tests += {
      'test-image-locking': [testblock],
      'test-nested-aio-poll': [],
    }
  endif
  if config_host_data.get('CONFIG_REPLICATION')
    tests += {'test-replication': [testblock]}
  endif
  tests += {'test-crypto-pbkdf': [io]}
endif

if have_system
  tests += {
    'ptimer-test': ['ptimer-test-stubs.c', meson.project_source_root() / 'hw/core/ptimer.c'],
    'test-iov': [],
    'test-opts-visitor': [testqapi],
    'test-xs-node': [qom],
    'test-virtio-dmabuf': [meson.project_source_root() / 'hw/display/virtio-dmabuf.c'],
    'test-qmp-cmds': [testqapi],
    'test-xbzrle': [migration],
    'test-util-sockets': ['socket-helpers.c'],
    'test-base64': [],
    'test-bufferiszero': [],
    'test-smp-parse': [qom, meson.project_source_root() / 'hw/core/machine-smp.c'],
    'test-vmstate': [migration, io],
    'test-yank': ['socket-helpers.c', qom, io, chardev]
  }
  if config_host_data.get('CONFIG_INOTIFY1')
    tests += {'test-util-filemonitor': []}
  endif

  # Some tests: test-char, test-qdev-global-props, and test-qga,
  # are not runnable under TSan due to a known issue.
  # https://github.com/google/sanitizers/issues/1116
  if not get_option('tsan')
    if host_os != 'windows'
        tests += {
          'test-char': ['socket-helpers.c', qom, io, chardev]
        }
    endif

    tests += {
      'test-qdev-global-props': [qom, hwcore]
    }
  endif
endif

if have_ga and host_os == 'linux'
  tests += {'test-qga': ['../qtest/libqmp.c']}
  test_deps += {'test-qga': qga}
endif

test_env = environment()
test_env.set('G_TEST_SRCDIR', meson.current_source_dir())
test_env.set('G_TEST_BUILDDIR', meson.current_build_dir())

slow_tests = {
  'test-aio-multithread' : 120,
  'test-bufferiszero': 60,
  'test-crypto-block' : 300,
  'test-crypto-tlscredsx509': 90,
  'test-crypto-tlssession': 90,
  'test-replication': 60,
  'test-xgrid-fuzz': 180,
  'test-xgrid-fuzz-block': 600,
}

foreach test_name, extra: tests
  src = [test_name + '.c']
  deps = [qemuutil]
  if extra.length() > 0
    # use a sourceset to quickly separate sources and deps
    test_ss = ss.source_set()
    test_ss.add(extra)
    src += test_ss.all_sources()
    deps += test_ss.all_dependencies()
  endif
  test_includes = []
  test_c_args = []
  if test_name == 'test-xgrid-shaders'
    # The pixel-shader generator includes the NV2A pgraph headers, which pull
    # in the target CPU definitions.
    test_includes += include_directories(
      '../../target/i386',
      '../../hw/xbox/nv2a/pgraph',
    )
    test_c_args += [
      '-DCOMPILING_PER_TARGET',
      '-DCONFIG_TARGET="i386-softmmu-config-target.h"',
      '-DCONFIG_DEVICES="i386-softmmu-config-devices.h"',
    ]
  endif
  exe = executable(test_name, src, genh, dependencies: deps,
                   include_directories: test_includes,
                   c_args: test_c_args)

  test(test_name, exe,
       depends: test_deps.get(test_name, []),
       env: test_env,
       args: ['--tap', '-k'],
       protocol: 'tap',
       timeout: slow_tests.get(test_name, 30),
       priority: slow_tests.get(test_name, 30),
       suite: ['unit'])
endforeach

# Recording containers are tested separately so the MP4 encoder stays
# optional and the AVI fallback is always covered by a test binary.
record_test = files('test-xgrid-record.c')
record_queue_test = executable(
  'test-xgrid-record-queue',
  files(
    'test-xgrid-record-queue.c',
    '../../xgrid-core/record/xgrid-record-queue.c',
  ),
  dependencies: [qemuutil],
)
test('test-xgrid-record-queue', record_queue_test,
     args: ['--tap', '-k'],
     protocol: 'tap',
     timeout: 60,
     suite: ['unit'])
stb_image_write_include = include_directories(
  '../../xgrid-core/thirdparty/stb_image_write',
)
record_avi = executable(
  'test-xgrid-record-avi',
  record_test + files(
    '../../xgrid-core/record/xgrid-record-avi.c',
    '../../xgrid-core/record/xgrid-record-encoder-names.c',
    '../../xgrid-core/record/xgrid-record-queue.c',
    '../../xgrid-core/record/stb_image_write_impl.c',
  ),
  include_directories: [stb_image_write_include],
  c_args: ['-Wno-missing-prototypes'],
  dependencies: [qemuutil, libm],
)
test('test-xgrid-record-avi', record_avi,
     args: ['--tap', '-k'],
     protocol: 'tap',
     timeout: 60,
     suite: ['unit'])

x264_test = dependency('x264', required: false)
if x264_test.found()
  record_mp4_deps = [qemuutil, libm, x264_test]
  if host_machine.system() == 'darwin'
    record_mp4_deps += dependency('appleframeworks', modules: [
      'VideoToolbox', 'CoreMedia', 'CoreVideo', 'CoreFoundation',
    ])
  endif
  record_mp4 = executable(
    'test-xgrid-record-mp4',
    record_test + files(
      '../../xgrid-core/record/xgrid-mp4.c',
      '../../xgrid-core/record/xgrid-record-mp4.c',
      '../../xgrid-core/record/xgrid-dynlib.c',
      '../../xgrid-core/record/xgrid-record-encoder.c',
      '../../xgrid-core/record/xgrid-record-encoder-names.c',
      '../../xgrid-core/record/xgrid-record-x264.c',
      '../../xgrid-core/record/xgrid-record-nvenc.c',
      '../../xgrid-core/record/xgrid-record-amf.c',
      '../../xgrid-core/record/xgrid-record-qsv.c',
      '../../xgrid-core/record/xgrid-record-videotoolbox.c',
      '../../xgrid-core/record/xgrid-record-queue.c',
    ),
    c_args: ['-DXGRID_RECORD_TEST_MP4=1'],
    dependencies: record_mp4_deps,
  )
  test('test-xgrid-record-mp4', record_mp4,
       args: ['--tap', '-k'],
       protocol: 'tap',
       timeout: 60,
       suite: ['unit'])
endif
