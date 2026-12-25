test_nv2a_texture_processing = executable(
  'test-nv2a-texture-processing',
  files(
    'test-nv2a-texture-processing.c',
    meson.project_source_root() / 'hw/xbox/nv2a/pgraph/texture.c',
    meson.project_source_root() / 'hw/xbox/nv2a/pgraph/s3tc.c',
  ),
  c_args: [
    '-DCOMPILING_PER_TARGET',
    '-DCONFIG_TARGET="i386-softmmu-config-target.h"',
    '-DCONFIG_DEVICES="i386-softmmu-config-devices.h"',
    '-ffunction-sections',
    '-fdata-sections',
  ],
  link_args: [
    '-Wl,--gc-sections',
  ],
  include_directories: [
    include_directories('../../..'),
    include_directories('../../../target/i386'),
    include_directories('../../../hw/xbox/nv2a/pgraph'),
  ],
  dependencies: [qemuutil],
  build_by_default: false,
)

test_env = environment()
if host_os == 'darwin'
  macos_arch = host_machine.cpu() == 'aarch64' ? 'arm64' : 'x86_64'
  test_env.prepend('DYLD_FALLBACK_LIBRARY_PATH', meson.project_source_root() / 'macos-libs' / macos_arch / 'opt/local/lib')
  test_env.prepend('DYLD_LIBRARY_PATH', meson.project_source_root() / 'macos-libs' / macos_arch / 'opt/local/lib')
endif

test('test-nv2a-texture-processing', test_nv2a_texture_processing,
     args: ['--tap', '-k'],
     protocol: 'tap',
     env: test_env,
     suite: ['xbox'])
