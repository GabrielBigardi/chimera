add_library(chimera_runtime STATIC src/runtime.c src/startup.c)
target_include_directories(chimera_runtime PUBLIC include)
set_target_properties(chimera_runtime PROPERTIES
    C_STANDARD 11
    C_STANDARD_REQUIRED YES
    C_EXTENSIONS NO
    POSITION_INDEPENDENT_CODE YES
    ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib")

if(CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    target_compile_options(chimera_runtime PRIVATE /W4 /WX)
else()
    target_compile_options(chimera_runtime PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

if(BUILD_TESTING)
    add_executable(runtime_tests tests/runtime_tests.c)
    target_link_libraries(runtime_tests PRIVATE chimera_runtime)
    set_target_properties(runtime_tests PROPERTIES C_STANDARD 11 C_STANDARD_REQUIRED YES)
    add_test(NAME runtime_output COMMAND runtime_tests)
    set_tests_properties(runtime_output PROPERTIES
        PASS_REGULAR_EXPRESSION "9223372036854775807.*-9223372036854775808.*true.*false.*runtime OK")
endif()

install(TARGETS chimera_runtime ARCHIVE DESTINATION lib)
install(FILES include/chi_runtime.h DESTINATION include)
