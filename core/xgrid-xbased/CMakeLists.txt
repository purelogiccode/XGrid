# XGrid fallback core host on xbased (GPL-3.0-or-later).
#
# Builds the xbased core libraries from core/xbased and the thin XGrid host in
# this folder (XGridXbasedCore). xbased's own dashboard target is configured
# by its CMake tree but not built here.
cmake_minimum_required(VERSION 3.20)
project(xgrid_xbased_host C CXX)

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

add_executable(XGridXbasedCore
  xgrid_main.c
  "${XB}/native/app/present.c")

target_include_directories(XGridXbasedCore BEFORE PRIVATE
  "${XB}/native/compat/win/include"
  "${CMAKE_CURRENT_LIST_DIR}/..")
target_compile_definitions(XGridXbasedCore PRIVATE
  _GNU_SOURCE WIN32_LEAN_AND_MEAN NOMINMAX _WIN32_WINNT=0x0A00)
target_compile_options(XGridXbasedCore PRIVATE
  "SHELL:-include nc_win_posix.h"
  -fno-delete-null-pointer-checks -g1 -msse4.1 -mpopcnt -Wall -Wno-unused-parameter)
target_link_options(XGridXbasedCore PRIVATE
  -Wl,--high-entropy-va -Wl,--dynamicbase -static)
target_link_libraries(XGridXbasedCore PRIVATE xbased_native xbased_hle SDL3::SDL3)
