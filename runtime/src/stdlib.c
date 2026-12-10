#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#ifdef _WIN32
/* The C runtime calls used here are bounded by their callers. */
#define _CRT_SECURE_NO_WARNINGS
#endif
#include "chi_runtime.h"

#include <errno.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <io.h>
#else
#include <unistd.h>
#include <sys/time.h>
#ifdef __APPLE__
#include <mach-o/dyld.h>
#endif
#endif

/* Runtime parts of the standard library (21.3). The status of the last call lives in the
   calling task's own thread, so a task that waits for I/O can't see another task's status. */
#if defined(_MSC_VER) && !defined(__clang__)
static __declspec(thread) int64_t last_status;
static __declspec(thread) char last_message[256];
#else
static _Thread_local int64_t last_status;
static _Thread_local char last_message[256];
#endif

enum { status_ok = 0, status_not_found = 1, status_permission = 2, status_exists = 3, status_other = 4, status_end = 5 };

static void set_status_from_errno(int error)
{
    last_status = error == ENOENT ? status_not_found : error == EACCES || error == EPERM ? status_permission :
        error == EEXIST ? status_exists : status_other;
    const char *text = strerror(error);
    size_t length = strlen(text);
    if (length >= sizeof last_message) { length = sizeof last_message - 1; }
    memcpy(last_message, text, length);
    last_message[length] = 0;
}
int64_t chi_std_status(void) { return last_status; }
chi_string *chi_std_message(void) { return chi_string_new(last_message, (int64_t)strlen(last_message)); }

static char *copy_path(chi_string *path)
{
    if (memchr(path->bytes, 0, (size_t)path->byte_length)) { return NULL; }
    char *copy = malloc((size_t)path->byte_length + 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, path->bytes, (size_t)path->byte_length + 1);
    return copy;
}

static FILE *open_file(const char *path, const char *mode)
{
#ifdef _WIN32
    wchar_t wide_mode[8];
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, NULL, 0);
    if (count <= 0) { errno = ENOENT; return NULL; }
    wchar_t *wide = malloc((size_t)count * sizeof(wchar_t));
    if (!wide) { chi_trap("out of memory", 13); }
    (void)MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, wide, count);
    (void)MultiByteToWideChar(CP_UTF8, 0, mode, -1, wide_mode, 8);
    FILE *file = _wfopen(wide, wide_mode);
    free(wide);
    return file;
#else
    return fopen(path, mode);
#endif
}

/* Reads a whole file; the result is empty when the call fails (check chi_std_status). */
chi_string *chi_fs_read(chi_string *path)
{
    char *name = copy_path(path);
    last_status = status_ok;
    char *buffer = NULL;
    size_t length = 0;
    int error = 0;
    if (!name) { error = ENOENT; }
    else
    {
        chi_blocking_begin();
        FILE *file = open_file(name, "rb");
        if (!file) { error = errno; }
        else
        {
            size_t capacity = 4096;
            buffer = malloc(capacity);
            while (buffer)
            {
                size_t read = fread(buffer + length, 1, capacity - length, file);
                length += read;
                if (read == 0) { break; }
                if (length == capacity)
                {
                    char *grown = realloc(buffer, capacity * 2);
                    if (!grown) { free(buffer); buffer = NULL; break; }
                    buffer = grown;
                    capacity *= 2;
                }
            }
            if (ferror(file)) { error = errno ? errno : EIO; }
            (void)fclose(file);
        }
        chi_blocking_end();
        free(name);
    }
    if (error) { set_status_from_errno(error); free(buffer); return chi_string_new("", 0); }
    if (!buffer) { chi_trap("out of memory", 13); }
    chi_string *text = chi_string_new(buffer, (int64_t)length);
    free(buffer);
    return text;
}

static int64_t write_file(chi_string *path, chi_string *text, const char *mode)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name) { set_status_from_errno(ENOENT); return last_status; }
    int error = 0;
    chi_blocking_begin();
    FILE *file = open_file(name, mode);
    if (!file) { error = errno; }
    else
    {
        if (fwrite(text->bytes, 1, (size_t)text->byte_length, file) != (size_t)text->byte_length) { error = errno ? errno : EIO; }
        if (fclose(file) != 0 && !error) { error = errno ? errno : EIO; }
    }
    chi_blocking_end();
    free(name);
    if (error) { set_status_from_errno(error); }
    return last_status;
}
int64_t chi_fs_write(chi_string *path, chi_string *text) { return write_file(path, text, "wb"); }
int64_t chi_fs_append(chi_string *path, chi_string *text) { return write_file(path, text, "ab"); }

int32_t chi_fs_exists(chi_string *path)
{
    char *name = copy_path(path);
    if (!name) { return 0; }
    FILE *file = open_file(name, "rb");
    free(name);
    if (!file) { return 0; }
    (void)fclose(file);
    return 1;
}

int64_t chi_fs_delete(chi_string *path)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name) { set_status_from_errno(ENOENT); return last_status; }
#ifdef _WIN32
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, name, -1, NULL, 0);
    wchar_t *wide = count > 0 ? malloc((size_t)count * sizeof(wchar_t)) : NULL;
    int failed = 1;
    if (wide)
    {
        (void)MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, name, -1, wide, count);
        failed = _wremove(wide) != 0;
        free(wide);
    }
    else { errno = ENOENT; }
#else
    int failed = remove(name) != 0;
#endif
    if (failed) { set_status_from_errno(errno); }
    free(name);
    return last_status;
}

/* Files opened with std.fs.open are owned by a `File` object, which closes them (14.4). */
int64_t chi_file_open(chi_string *path, int64_t mode)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name) { set_status_from_errno(ENOENT); return 0; }
    const char *modes[] = { "rb", "wb", "ab" };
    chi_blocking_begin();
    FILE *file = open_file(name, modes[mode < 0 || mode > 2 ? 0 : mode]);
    int error = file ? 0 : errno;
    chi_blocking_end();
    free(name);
    if (!file) { set_status_from_errno(error); return 0; }
    return (int64_t)(intptr_t)file;
}
chi_string *chi_file_read_line(int64_t handle)
{
    FILE *file = (FILE *)(intptr_t)handle;
    last_status = status_ok;
    size_t capacity = 128, length = 0;
    char *buffer = malloc(capacity);
    if (!buffer) { chi_trap("out of memory", 13); }
    int read = EOF;
    chi_blocking_begin();
    while ((read = fgetc(file)) != EOF && read != '\n')
    {
        if (length + 1 == capacity)
        {
            char *grown = realloc(buffer, capacity * 2);
            if (!grown) { break; }
            buffer = grown;
            capacity *= 2;
        }
        buffer[length++] = (char)read;
    }
    int failed = ferror(file);
    chi_blocking_end();
    if (failed) { set_status_from_errno(errno ? errno : EIO); }
    else if (read == EOF && length == 0) { last_status = status_end; }
    if (length > 0 && buffer[length - 1] == '\r') { length--; }
    chi_string *line = chi_string_new(buffer, (int64_t)length);
    free(buffer);
    return line;
}
int64_t chi_file_write(int64_t handle, chi_string *text)
{
    FILE *file = (FILE *)(intptr_t)handle;
    last_status = status_ok;
    chi_blocking_begin();
    size_t written = fwrite(text->bytes, 1, (size_t)text->byte_length, file);
    int error = written == (size_t)text->byte_length ? 0 : errno ? errno : EIO;
    chi_blocking_end();
    if (error) { set_status_from_errno(error); }
    return last_status;
}
void chi_file_close(int64_t handle)
{
    if (handle != 0) { (void)fclose((FILE *)(intptr_t)handle); }
}

/* std.io */
chi_string *chi_io_read_line(void)
{
    (void)fflush(stdout);
    return chi_file_read_line((int64_t)(intptr_t)stdin);
}

/* std.time */
int64_t chi_time_now(void)
{
#ifdef _WIN32
    FILETIME time;
    GetSystemTimePreciseAsFileTime(&time);
    uint64_t ticks = ((uint64_t)time.dwHighDateTime << 32) | time.dwLowDateTime;
    return (int64_t)((ticks - 116444736000000000ULL) / 10000ULL);
#else
    struct timespec now;
    (void)clock_gettime(CLOCK_REALTIME, &now);
    return (int64_t)now.tv_sec * 1000 + now.tv_nsec / 1000000;
#endif
}
int64_t chi_time_monotonic(void)
{
#ifdef _WIN32
    LARGE_INTEGER counter, frequency;
    (void)QueryPerformanceCounter(&counter);
    (void)QueryPerformanceFrequency(&frequency);
    return (int64_t)((double)counter.QuadPart * 1e9 / (double)frequency.QuadPart);
#else
    struct timespec now;
    (void)clock_gettime(CLOCK_MONOTONIC, &now);
    return (int64_t)now.tv_sec * 1000000000LL + now.tv_nsec;
#endif
}

/* std.env */
chi_string *chi_env_get(chi_string *name)
{
    last_status = status_not_found;
    if (memchr(name->bytes, 0, (size_t)name->byte_length) || memchr(name->bytes, '=', (size_t)name->byte_length)) { return chi_string_new("", 0); }
#ifdef _WIN32
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, name->bytes, -1, NULL, 0);
    if (count <= 0) { return chi_string_new("", 0); }
    wchar_t *wide = malloc((size_t)count * sizeof(wchar_t));
    if (!wide) { chi_trap("out of memory", 13); }
    (void)MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, name->bytes, -1, wide, count);
    DWORD size = GetEnvironmentVariableW(wide, NULL, 0);
    if (size == 0) { free(wide); return chi_string_new("", 0); }
    wchar_t *value = malloc((size_t)size * sizeof(wchar_t));
    if (!value) { chi_trap("out of memory", 13); }
    DWORD written = GetEnvironmentVariableW(wide, value, size);
    free(wide);
    int bytes = WideCharToMultiByte(CP_UTF8, 0, value, (int)written, NULL, 0, NULL, NULL);
    char *utf8 = malloc((size_t)bytes + 1);
    if (!utf8) { chi_trap("out of memory", 13); }
    (void)WideCharToMultiByte(CP_UTF8, 0, value, (int)written, utf8, bytes, NULL, NULL);
    free(value);
    chi_string *result = chi_string_new(utf8, bytes);
    free(utf8);
    last_status = status_ok;
    return result;
#else
    const char *value = getenv(name->bytes);
    if (!value) { return chi_string_new("", 0); }
    last_status = status_ok;
    return chi_string_new(value, (int64_t)strlen(value));
#endif
}
chi_string *chi_env_program_path(void)
{
#ifdef _WIN32
    wchar_t buffer[32768];
    DWORD length = GetModuleFileNameW(NULL, buffer, 32768);
    int bytes = WideCharToMultiByte(CP_UTF8, 0, buffer, (int)length, NULL, 0, NULL, NULL);
    char *utf8 = malloc((size_t)bytes + 1);
    if (!utf8) { chi_trap("out of memory", 13); }
    (void)WideCharToMultiByte(CP_UTF8, 0, buffer, (int)length, utf8, bytes, NULL, NULL);
    chi_string *result = chi_string_new(utf8, bytes);
    free(utf8);
    return result;
#elif defined(__APPLE__)
    char buffer[4096];
    uint32_t size = sizeof buffer;
    if (_NSGetExecutablePath(buffer, &size) != 0) { return chi_string_new("", 0); }
    return chi_string_new(buffer, (int64_t)strlen(buffer));
#else
    char buffer[4096];
    ssize_t length = readlink("/proc/self/exe", buffer, sizeof buffer - 1);
    if (length < 0) { return chi_string_new("", 0); }
    return chi_string_new(buffer, (int64_t)length);
#endif
}

/* std.process: ends the program at once, without waiting for tasks or destructors. */
void chi_process_exit(int64_t code)
{
    (void)fflush(NULL);
    _Exit((int)code);
}

/* std.math */
double chi_math_sqrt(double value) { return sqrt(value); }
double chi_math_pow(double base, double exponent) { return pow(base, exponent); }
double chi_math_floor(double value) { return floor(value); }
double chi_math_ceil(double value) { return ceil(value); }
double chi_math_round(double value) { return round(value); }
double chi_math_trunc(double value) { return trunc(value); }
double chi_math_sin(double value) { return sin(value); }
double chi_math_cos(double value) { return cos(value); }
double chi_math_tan(double value) { return tan(value); }
double chi_math_asin(double value) { return asin(value); }
double chi_math_acos(double value) { return acos(value); }
double chi_math_atan(double value) { return atan(value); }
double chi_math_atan2(double y, double x) { return atan2(y, x); }
double chi_math_exp(double value) { return exp(value); }
double chi_math_log(double value) { return log(value); }
double chi_math_log10(double value) { return log10(value); }
double chi_math_log2(double value) { return log2(value); }
double chi_math_hypot(double x, double y) { return hypot(x, y); }
