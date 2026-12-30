#include "chi_runtime.h"

#include <stdio.h>
#include <stdlib.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#endif

/* The compiler emits this function with the C calling convention. */
extern int64_t chi_main(void);

int main(int argc, char **argv)
{
    char here;
    chi_main_stack = &here;
    chi_runtime_init();
#ifdef _WIN32
    /* CRT argv uses the active code page; Chimera arguments are UTF-8. */
    int count = 0;
    wchar_t **wide = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!wide) { chi_trap("could not read program arguments", 32); }
    char **utf8 = calloc((size_t)count, sizeof(char *));
    if (!utf8) { chi_trap("out of memory", 13); }
    for (int index = 0; index < count; index++)
    {
        int length = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, wide[index], -1, NULL, 0, NULL, NULL);
        if (length == 0) { chi_trap("invalid Unicode argument", 24); }
        utf8[index] = malloc((size_t)length);
        if (!utf8[index]) { chi_trap("out of memory", 13); }
        (void)WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, wide[index], -1, utf8[index], length, NULL, NULL);
    }
    LocalFree(wide);
    (void)argc; (void)argv;
    chi_runtime_set_args(count, utf8);
#else
    chi_runtime_set_args(argc, argv);
#endif
    int64_t exit_code = chi_main();
    if (chi_leak_reporter) { chi_leak_reporter(); }
#ifdef _WIN32
    for (int index = 0; index < count; index++) { free(utf8[index]); }
    free(utf8);
#endif
#ifdef CHI_TEST_LIFETIME_CHECKS
#ifdef _WIN32
    int check_lifetimes = GetEnvironmentVariableW(L"CHIMERA_TEST_CHECK_LEAKS", NULL, 0) > 0;
#else
    int check_lifetimes = getenv("CHIMERA_TEST_CHECK_LEAKS") != NULL;
#endif
    if (check_lifetimes && chi_live_objects() != 0)
    {
        (void)fprintf(stderr, "runtime ownership check: %lld live objects at program exit\n", (long long)chi_live_objects());
        return 1;
    }
#endif
    (void)fflush(NULL);
    return (int)exit_code;
}
