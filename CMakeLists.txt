cmake_minimum_required(VERSION 3.24)
# Match Clang's object-file linker default and avoid a runtime DLL prerequisite.
# Debug information remains enabled independently of the CRT configuration.
set(CMAKE_MSVC_RUNTIME_LIBRARY MultiThreaded)
project(ChimeraRuntime VERSION 0.1.0 LANGUAGES C)

include(CTest)
add_subdirectory(runtime)
