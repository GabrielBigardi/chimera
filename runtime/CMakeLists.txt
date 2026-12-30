add_library(chimera_runtime STATIC src/runtime.c src/startup.c src/memory.c src/strings.c src/floats.c src/lists.c src/errors.c
    src/maps.c src/objects.c src/tasks.c src/stdlib.c src/json.c src/http.c src/net.c src/regex.c src/automaton.c src/hash.c src/compress.c src/csv.c src/leaks.c
    src/sqlite.c third_party/sqlite/sqlite3.c)
# SQLite as its authors ship it (third_party/sqlite/README.md), with its own warnings off, and the
# options SQLite recommends for a library: no extension loading, deprecated interfaces or shared
# cache; full-text search (FTS5) and math functions on. scripts/build-target-kit.ps1 uses the same.
set(CHIMERA_SQLITE_OPTIONS SQLITE_DQS=0 SQLITE_DEFAULT_MEMSTATUS=0 SQLITE_OMIT_DEPRECATED SQLITE_OMIT_LOAD_EXTENSION
    SQLITE_OMIT_SHARED_CACHE SQLITE_LIKE_DOESNT_MATCH_BLOBS SQLITE_ENABLE_FTS5 SQLITE_ENABLE_MATH_FUNCTIONS SQLITE_THREADSAFE=1)
set_source_files_properties(third_party/sqlite/sqlite3.c PROPERTIES COMPILE_DEFINITIONS "${CHIMERA_SQLITE_OPTIONS}")
if(CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    set_source_files_properties(third_party/sqlite/sqlite3.c PROPERTIES COMPILE_OPTIONS "/w")
else()
    set_source_files_properties(third_party/sqlite/sqlite3.c PROPERTIES COMPILE_OPTIONS "-w")
endif()
target_include_directories(chimera_runtime PRIVATE third_party/sqlite)
if(UNIX)
    find_package(Threads REQUIRED)
    target_link_libraries(chimera_runtime PUBLIC Threads::Threads m)
endif()
target_include_directories(chimera_runtime PUBLIC include)
set_target_properties(chimera_runtime PROPERTIES
    C_STANDARD 11
    C_STANDARD_REQUIRED YES
    C_EXTENSIONS NO
    POSITION_INDEPENDENT_CODE YES
    ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib")

# Each function and variable in a section of its own, so that linking a release build leaves out what the program doesn't
# use. scripts/build-target-kit.* does the same. Mach-O needs no option for that.
if(CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    target_compile_options(chimera_runtime PRIVATE /Gy /Gw)
elseif(NOT APPLE)
    target_compile_options(chimera_runtime PRIVATE -ffunction-sections -fdata-sections)
endif()

if(CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    target_compile_options(chimera_runtime PRIVATE /W4 /WX)
else()
    target_compile_options(chimera_runtime PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

if(BUILD_TESTING)
    target_compile_definitions(chimera_runtime PRIVATE CHI_TEST_LIFETIME_CHECKS)
    add_executable(runtime_tests tests/runtime_tests.c)
    target_link_libraries(runtime_tests PRIVATE chimera_runtime)
    set_target_properties(runtime_tests PROPERTIES C_STANDARD 11 C_STANDARD_REQUIRED YES)
    add_test(NAME runtime_output COMMAND runtime_tests)
    set_tests_properties(runtime_output PROPERTIES
        PASS_REGULAR_EXPRESSION "9223372036854775807.*-9223372036854775808.*true.*false.*runtime OK")
    add_executable(memory_tests tests/memory_tests.c)
    target_link_libraries(memory_tests PRIVATE chimera_runtime)
    if(UNIX)
        target_link_libraries(memory_tests PRIVATE m)
    endif()
    set_target_properties(memory_tests PROPERTIES C_STANDARD 11 C_STANDARD_REQUIRED YES)
    add_test(NAME runtime_memory COMMAND memory_tests)
endif()

install(TARGETS chimera_runtime ARCHIVE DESTINATION lib)
install(FILES include/chi_runtime.h DESTINATION include)
