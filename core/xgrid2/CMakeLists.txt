# XGrid fallback core host on xbased (GPL-3.0-or-later).
#
# Builds the xbased core libraries from core/xbased and the thin XGrid host in
# this folder (XGridCore2). The tracked xbased tree no longer carries xbased's
# dashboard or front-end UI.
cmake_minimum_required(VERSION 3.20)
project(xgrid_xbased_host C CXX)

find_package(Threads REQUIRED)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# xbased's core uses the x86-64 translator on x86-64 hosts.
set(XBASED_CPU_BACKEND "x86jit" CACHE STRING "xbased guest CPU backend")
# The pinned third-party sources fetched by core/xbased/tools/fetch_deps.sh
# (scripts/build-native-xbased.ps1 passes the path).
set(NC_DEPS "${CMAKE_CURRENT_LIST_DIR}/../../wt-data/xbased-deps" CACHE PATH "xbased third-party sources")

set(XB "${CMAKE_CURRENT_LIST_DIR}/../xbased")
add_subdirectory("${XB}/native" "${CMAKE_BINARY_DIR}/xbased")

add_executable(XGridCore2
  xgrid_main.c
  xgrid2_audio.c
  xgrid2_cli.c
  xgrid2_control.c
  xgrid2_disc_probe.c
  xgrid2_disc_swap.c
  xgrid2_display.c
  xgrid2_events.c
  xgrid2_filter.c
  xgrid2_frame_hash.c
  xgrid2_hotkeys.c
  xgrid2_http.c
  xgrid2_input.c
  xgrid2_layout.c
  xgrid2_media.c
  xgrid2_media_path.c
  xgrid2_memory.c
  xgrid2_mods.c
  xgrid2_mouse.c
  xgrid2_overlay.c
  xgrid2_pacing.c
  xgrid2_pad.c
  xgrid2_preset.c
  xgrid2_record.c
  xgrid2_server.c
  xgrid2_session.c
  xgrid2_standalone.c
  xgrid2_state.c
  xgrid2_xgdi.c
  xgrid2_xmu.c
  "${CMAKE_CURRENT_LIST_DIR}/../xgrid-core/input/xgrid-input-latency.c"
  "${CMAKE_CURRENT_LIST_DIR}/../xgrid-core/settings/xgrid-settings.c"
  xgrid-core-compat/xgrid_event_compat.c
  present.c
  vsync.c)
if(WIN32)
  target_sources(XGridCore2 PRIVATE win_aslr.c)
endif()

# xbased's libraries carry ThinLTO bitcode in Release builds. The host target
# is defined outside that subdirectory, so it must opt into the same LTO link
# step; otherwise a linker such as GNU ld refuses the bitcode archives.
if(XBASED_LTO AND CMAKE_BUILD_TYPE STREQUAL "Release")
  include(CheckIPOSupported)
  check_ipo_supported(RESULT xgrid2_ipo LANGUAGES C CXX)
  if(xgrid2_ipo)
    set_property(TARGET XGridCore2 PROPERTY INTERPROCEDURAL_OPTIMIZATION TRUE)
  endif()
endif()

target_include_directories(XGridCore2 BEFORE PRIVATE
  "${CMAKE_CURRENT_LIST_DIR}"
  "${CMAKE_CURRENT_LIST_DIR}/xgrid-core-compat"
  "${CMAKE_CURRENT_LIST_DIR}/..")
if(WIN32)
  target_include_directories(XGridCore2 BEFORE PRIVATE
    "${XB}/native/compat/win/include")
endif()
target_compile_definitions(XGridCore2 PRIVATE _GNU_SOURCE)
target_compile_options(XGridCore2 PRIVATE
  -fno-delete-null-pointer-checks -g1 -Wall -Wno-unused-parameter)
if(CMAKE_SYSTEM_PROCESSOR MATCHES "x86_64|AMD64|amd64")
  target_compile_options(XGridCore2 PRIVATE -msse4.1 -mpopcnt)
endif()
if(WIN32)
  target_compile_definitions(XGridCore2 PRIVATE
    WIN32_LEAN_AND_MEAN NOMINMAX _WIN32_WINNT=0x0A00)
  target_compile_options(XGridCore2 PRIVATE
    "SHELL:-include nc_win_posix.h")
  target_link_options(XGridCore2 PRIVATE
    -Wl,--high-entropy-va -Wl,--dynamicbase -static)
endif()
target_link_libraries(XGridCore2 PRIVATE xbased_native xbased_hle SDL3::SDL3)
if(UNIX)
  target_link_libraries(XGridCore2 PRIVATE m)
endif()
if(UNIX AND NOT APPLE)
  target_link_libraries(XGridCore2 PRIVATE rt)
endif()

# Dependency-free host protocol test; build explicitly with
# `ninja -C <build> XGridCore2HostTests` (not part of the default target).
add_executable(XGridCore2HostTests EXCLUDE_FROM_ALL
  tests/xgrid2_control_test.c
  xgrid2_audio.c
  xgrid2_cli.c
  xgrid2_control.c
  xgrid2_disc_probe.c
  xgrid2_disc_swap.c
  xgrid2_display.c
  xgrid2_events.c
  xgrid2_filter.c
  xgrid2_frame_hash.c
  xgrid2_hotkeys.c
  xgrid2_http.c
  xgrid2_input.c
  xgrid2_layout.c
  xgrid2_media.c
  xgrid2_memory.c
  xgrid2_mods.c
  xgrid2_mouse.c
  xgrid2_overlay.c
  xgrid2_pacing.c
  xgrid2_pad.c
  xgrid2_preset.c
  xgrid2_record.c
  xgrid2_server.c
  xgrid2_session.c
  xgrid2_standalone.c
  xgrid2_state.c
  xgrid2_xgdi.c
  xgrid2_xmu.c
  "${CMAKE_CURRENT_LIST_DIR}/../xgrid-core/input/xgrid-input-latency.c"
  "${CMAKE_CURRENT_LIST_DIR}/../xgrid-core/settings/xgrid-settings.c"
  xgrid-core-compat/xgrid_event_compat.c
  xgrid-core-compat/xgrid_qemu_compat.c
  "${XB}/native/core/console_profile.c"
  "${XB}/native/cpu/cpu_pace.c")
target_include_directories(XGridCore2HostTests PRIVATE
  "${CMAKE_CURRENT_LIST_DIR}"
  "${CMAKE_CURRENT_LIST_DIR}/.."
  "${CMAKE_CURRENT_LIST_DIR}/xgrid-core-compat"
  "${XB}")
target_compile_definitions(XGridCore2HostTests PRIVATE _GNU_SOURCE)
target_compile_options(XGridCore2HostTests PRIVATE -Wall -Wextra -Wno-unused-parameter)
target_link_libraries(XGridCore2HostTests PRIVATE Threads::Threads)
if(WIN32)
  target_link_libraries(XGridCore2HostTests PRIVATE ws2_32)
endif()
if(UNIX)
  target_link_libraries(XGridCore2HostTests PRIVATE m)
endif()
if(UNIX AND NOT APPLE)
  target_link_libraries(XGridCore2HostTests PRIVATE rt)
endif()
