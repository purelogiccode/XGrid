project('dsp56300', version: '1.0.0')

fs = import('fs')

host_cpu = host_machine.cpu_family()
host_os = host_machine.system()

if host_os == 'darwin'
  os_suffix = 'apple-darwin'
elif host_os == 'windows'
  os_suffix = (host_cpu == 'aarch64') ? 'pc-windows-gnullvm' : 'pc-windows-gnu'
elif host_os == 'linux'
  os_suffix = 'unknown-linux-gnu'
else
  error('Unsupported host OS: ' + host_os)
endif
rust_target = host_cpu + '-' + os_suffix

# Release archive hashes for dsp56300 1.0.0. A downloaded archive is verified
# before it is unpacked; delete a mismatched archive and reconfigure to refetch.
archive_hashes = {
  'aarch64-apple-darwin': 'a97c73ad57a8f53b7412c671ae42cad2626bfbaab3c4492ccc1d9e91d8d001e3',
  'aarch64-pc-windows-gnullvm': '4c000ab2cb76f376b7397281c4d75973683131b2fcb0ab63149daa8d647365dd',
  'aarch64-unknown-linux-gnu': 'c58db50c3d39d8c4a5f28d01cfeed9849082422420c55e0c0d85bc1eabb5bd42',
  'x86_64-apple-darwin': 'db41ee8a7229c100aa7165eb434ceae76fb3bbf994916ab0de8ea05fdb967a48',
  'x86_64-pc-windows-gnu': '6ec091d3e4b6e6e6276b474c852736449d7f538a1f8826a89e3cb6e787bc5ac6',
  'x86_64-unknown-linux-gnu': 'e16ef45da9572815d43ab89d030029b898e71226a265468a22591e0171df4b60',
}
if rust_target not in archive_hashes
  error('No dsp56300 archive hash for ' + rust_target)
endif
expected_hash = archive_hashes[rust_target]

ver = meson.project_version()
prefix = 'dsp56300-@0@-@1@'.format(ver, rust_target)
archive = '@0@.tar.gz'.format(prefix)
url = 'https://github.com/xemu-project/dsp56300/releases/download/v@0@/@1@'.format(ver, archive)
lib = meson.current_build_dir() / prefix / 'lib' / 'libdsp56300_emu_ffi.a'

if not fs.exists(lib)
  src_archive = meson.current_source_dir() / archive
  if not fs.exists(src_archive)
    message('Downloading dsp56300 @0@ for @1@...'.format(ver, rust_target))
    run_command(find_program('curl'), '-fsSL', url, '-o', src_archive, check: true)
  endif
  actual_hash = fs.hash(src_archive, 'sha256')
  if actual_hash != expected_hash
    error('dsp56300 archive checksum mismatch for @0@: expected @1@, got @2@'.format(
      rust_target, expected_hash, actual_hash))
  endif
  # The subproject build directory does not exist on a fresh configure, and GNU
  # tar treats a Windows path's drive letter as a remote host.
  if not fs.exists(meson.current_build_dir())
    fs.mkdir(meson.current_build_dir())
  endif
  tar_args = ['xzf', src_archive, '-C', meson.current_build_dir()]
  if host_os == 'windows'
    tar_args += ['--force-local']
  endif
  run_command('tar', tar_args, check: true)
endif

link_args = []
if host_os == 'linux'
  link_args = ['-lpthread', '-ldl', '-lm']
elif host_os == 'windows'
  link_args = ['-lbcrypt', '-lntdll', '-luserenv', '-lws2_32']
elif host_os == 'darwin'
  link_args = ['-lpthread', '-lm', '-framework', 'Security']
endif

dsp56300_dep = declare_dependency(
  link_args: [lib] + link_args,
  include_directories: include_directories(prefix / 'include'),
)

meson.override_dependency('dsp56300-emu-ffi', dsp56300_dep)
