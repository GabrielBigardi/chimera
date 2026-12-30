#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#include "chi_runtime.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#include <windows.h>
#else
#include <sys/stat.h>
#include <unistd.h>
#endif

/* Whether each printed line is written out at once: yes for a terminal or a pipe, where someone
   may be watching, such as a log viewer. Output to a regular file keeps a buffer, which is written
   out whenever the program waits (chi_flush_output), so bulk output stays fast (21.1). */
static int flush_lines = 1;

#ifdef __wasm32__
_Static_assert(sizeof(void *) == 4, "32-bit WebAssembly has 4-byte pointers");
#else
_Static_assert(sizeof(void *) == 8, "Chimera requires a 64-bit target");
#endif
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
    flush_lines = GetFileType(GetStdHandle(STD_OUTPUT_HANDLE)) != FILE_TYPE_DISK;
#else
    struct stat info;
    flush_lines = fstat(STDOUT_FILENO, &info) != 0 || !S_ISREG(info.st_mode);
#endif
}

static FILE *output_stream(int32_t to_stderr)
{
    return to_stderr ? stderr : stdout;
}

static void end_line(FILE *stream)
{
    (void)fputc('\n', stream);
    if (stream == stdout && flush_lines) { (void)fflush(stream); }
}

chi_thread_local const char *chi_main_stack;

void chi_flush_output(void) { (void)fflush(stdout); }

/* std.io's output: no line break after it, but as print's lines, it reaches a terminal or a pipe at once. */
static void write_output(const void *bytes, int64_t length)
{
    if (length > 0) { (void)fwrite(bytes, 1, (size_t)length, stdout); }
    if (flush_lines) { (void)fflush(stdout); }
}
void chi_io_write(chi_string *text) { write_output(text->bytes, text->byte_length); }
void chi_io_write_bytes(chi_list *bytes) { write_output(bytes->elements, bytes->length); }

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
    end_line(stream);
}

void chi_print_int(int64_t value, int32_t to_stderr)
{
    FILE *stream = output_stream(to_stderr);
    (void)fprintf(stream, "%" PRId64, value);
    end_line(stream);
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
