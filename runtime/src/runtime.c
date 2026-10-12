#include "chi_runtime.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

_Static_assert(sizeof(void *) == 8, "Chimera requires a 64-bit target");
_Static_assert(sizeof(int64_t) == 8, "Chimera int must be 64 bits");

void chi_runtime_init(void)
{
#ifdef _WIN32
    /* UTF-8 bytes and LF output must survive Windows text stream translation. */
    if (_setmode(_fileno(stdout), _O_BINARY) == -1 ||
        _setmode(_fileno(stderr), _O_BINARY) == -1)
    {
        exit(70);
    }
#endif
}

static FILE *output_stream(int32_t to_stderr)
{
    return to_stderr ? stderr : stdout;
}

void chi_print_text(const char *text, int64_t length, int32_t to_stderr)
{
    FILE *stream = output_stream(to_stderr);
    if (length < 0 || (uint64_t)length > SIZE_MAX)
    {
        chi_trap("invalid string length", 21);
    }
    if (length != 0)
    {
        (void)fwrite(text, 1, (size_t)length, stream);
    }
    (void)fputc('\n', stream);
}

void chi_print_int(int64_t value, int32_t to_stderr)
{
    (void)fprintf(output_stream(to_stderr), "%" PRId64 "\n", value);
}

void chi_print_bool(int32_t value, int32_t to_stderr)
{
    chi_print_text(value ? "true" : "false", value ? 4 : 5, to_stderr);
}

_Noreturn void chi_trap(const char *message, int64_t length)
{
    (void)fputs("trap: ", stderr);
    chi_print_text(message, length, 1);
    (void)fflush(NULL);
    exit(70);
}
