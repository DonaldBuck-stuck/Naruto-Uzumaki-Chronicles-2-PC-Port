cmake_minimum_required(VERSION 3.21)
project(NarutoUC2PC LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(PS2X_BUILD_RECOMP OFF CACHE BOOL "" FORCE)
set(PS2X_BUILD_ANALYZER OFF CACHE BOOL "" FORCE)
set(PS2X_BUILD_TEST OFF CACHE BOOL "" FORCE)
set(PS2X_BUILD_STUDIO OFF CACHE BOOL "" FORCE)
set(PS2X_ENABLE_LTO OFF CACHE BOOL "" FORCE)
set(PS2X_ENABLE_AGRESSIVE_LOGS OFF CACHE BOOL "" FORCE)
set(PS2X_ENABLE_RUNNER_UNITY_BUILD OFF CACHE BOOL "" FORCE)

if(NOT MSVC)
    # The code reads the same memory as different types and lets numbers overflow, as Visual Studio allows.
    add_compile_options("$<$<COMPILE_LANGUAGE:C,CXX>:-fno-strict-aliasing;-fwrapv;-w>")
    add_compile_definitions(_WIN32_WINNT=0x0A00 NTDDI_VERSION=0x0A000008) # the interfaces of Windows 10
endif()

add_subdirectory(tools/PS2Recomp)

set(GEN "${CMAKE_CURRENT_SOURCE_DIR}/generated/eu")
set(UNITY "${CMAKE_CURRENT_SOURCE_DIR}/generated/eu-unity")
set(RT "${CMAKE_CURRENT_SOURCE_DIR}/tools/PS2Recomp/ps2xRuntime")

# The batches are prepared by build-game.ps1.
file(GLOB GAME_UNITS CONFIGURE_DEPENDS "${UNITY}/unit_*.cpp")
if(NOT GAME_UNITS)
    message(FATAL_ERROR "${UNITY}/unit_*.cpp are missing, run build-game.ps1")
endif()

target_sources(ps2EntryRunner PRIVATE ${GAME_UNITS} "${GEN}/register_functions.cpp")
# Changes of this game's controls for PC.
target_sources(ps2EntryRunner PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_controls.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_pointer.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_mouths.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_hints.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_test.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_scenes.cpp")
set_source_files_properties("${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_controls.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_pointer.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_mouths.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_hints.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_test.cpp" "${CMAKE_CURRENT_SOURCE_DIR}/port/uc2_scenes.cpp" TARGET_DIRECTORY ps2EntryRunner PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
# The icon.
target_sources(ps2EntryRunner PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/port/icon.rc")
set_source_files_properties("${CMAKE_CURRENT_SOURCE_DIR}/port/icon.rc" TARGET_DIRECTORY ps2EntryRunner PROPERTIES INCLUDE_DIRECTORIES "${CMAKE_CURRENT_SOURCE_DIR}/port")
# Programs of the VU1 processor translated ahead (tools/vu1gen).
file(GLOB VU1_UNITS CONFIGURE_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/generated/eu-vu1/vu1_*.cpp")
target_sources(ps2EntryRunner PRIVATE ${VU1_UNITS})
set_source_files_properties(${VU1_UNITS} TARGET_DIRECTORY ps2EntryRunner PROPERTIES SKIP_PRECOMPILE_HEADERS ON)

target_include_directories(ps2EntryRunner PRIVATE "${GEN}")
target_precompile_headers(ps2EntryRunner PRIVATE
    "${GEN}/ps2_recompiled_functions.h"
    "${GEN}/ps2_recompiled_stubs.h")
if(MSVC)
    target_compile_options(ps2EntryRunner PRIVATE /bigobj)
endif()

# PS2Recomp's empty table of functions would clash with the generated one.
set_source_files_properties("${RT}/src/runner/register_functions.cpp"
    DIRECTORY "${RT}"
    PROPERTIES HEADER_FILE_ONLY TRUE)
