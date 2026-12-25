test_nv2a_vk_reports = executable(
  'test-nv2a-vk-reports',
  files(
    'test-nv2a-vk-reports.c',
    meson.project_source_root() / 'hw/xbox/nv2a/pgraph/vk/reports.c',
  ),
  c_args: [
    '-DCOMPILING_PER_TARGET',
    '-DCONFIG_TARGET="i386-softmmu-config-target.h"',
    '-DCONFIG_DEVICES="i386-softmmu-config-devices.h"',
  ],
  include_directories: [
    include_directories('../../..'),
    include_directories('../../../target/i386'),
    include_directories('../../../hw/xbox/nv2a/pgraph'),
    include_directories('../../../hw/xbox/nv2a/pgraph/vk'),
    include_directories('../../../hw/xbox/nv2a/pgraph/thirdparty/gloffscreen'),
  ],
  dependencies: [qemuutil, vulkan, volk, libglslang, vma, spirv_reflect],
  build_by_default: false,
)

test_env = environment()
if host_os == 'darwin'
  macos_arch = host_machine.cpu() == 'aarch64' ? 'arm64' : host_machine.cpu()
  test_env.prepend('DYLD_FALLBACK_LIBRARY_PATH', meson.project_source_root() / 'macos-libs' / macos_arch / 'opt/local/lib')
  test_env.prepend('DYLD_LIBRARY_PATH', meson.project_source_root() / 'macos-libs' / macos_arch / 'opt/local/lib')
endif

test('test-nv2a-vk-reports', test_nv2a_vk_reports,
     args: ['--tap', '-k'],
     protocol: 'tap',
     env: test_env,
     suite: ['xbox'])
