#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#ifdef _WIN32
/* The C runtime calls used here are bounded by their callers. */
#define _CRT_SECURE_NO_WARNINGS
#define _CRT_RAND_S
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
#include <fcntl.h>
#include <io.h>
#else
#include <dirent.h>
#include <fcntl.h>
#include <poll.h>
#include <sys/stat.h>
#include <unistd.h>
#include <sys/time.h>
#ifdef __wasi__
/* WASI's random source; its headers declare this only with extension macros. */
int getentropy(void *buffer, size_t length);
#else
#include <signal.h>
#include <spawn.h>
#include <sys/wait.h>
extern char **environ;
/* glibc 2.29 and macOS 10.15 have this, but hide it without their extension macros. */
int posix_spawn_file_actions_addchdir_np(posix_spawn_file_actions_t *actions, const char *path);
#endif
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
/* For other runtime files, such as http.c, that report std failures. */
void chi_set_status(int64_t status, const char *message)
{
    last_status = status;
    size_t length = message ? strlen(message) : 0;
    if (length >= sizeof last_message) { length = sizeof last_message - 1; }
    if (length > 0) { memcpy(last_message, message, length); }
    last_message[length] = 0;
}
chi_string *chi_std_message(void) { return chi_string_new_lossy(last_message, (int64_t)strlen(last_message)); }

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
#elif defined(__wasi__)
    return fopen(path, mode);
#else
    /* A program that's started meanwhile mustn't get the file too. */
    int flags = mode[0] == 'r' ? O_RDONLY : O_WRONLY | O_CREAT | (mode[0] == 'a' ? O_APPEND : O_TRUNC);
    int descriptor = open(path, flags | O_CLOEXEC, 0666);
    if (descriptor < 0) { return NULL; }
    FILE *file = fdopen(descriptor, mode);
    if (!file) { int error = errno; (void)close(descriptor); errno = error; }
    return file;
#endif
}

/* Reads a whole file into a malloc'd buffer, after `room` bytes and with room for one more; reports a failure and returns
   NULL. */
static char *read_whole_file(chi_string *path, size_t room, int64_t *length)
{
    char *name = copy_path(path);
    last_status = status_ok;
    *length = 0;
    char *buffer = NULL;
    int error = 0;
    if (!name) { error = ENOENT; }
    else
    {
        chi_blocking_begin();
        FILE *file = open_file(name, "rb");
        if (!file) { error = errno; }
        else
        {
            size_t capacity = room + 4096, used = room;
            /* An ordinary file says how large it is; one byte more shows that it ends there. */
            if (fseek(file, 0, SEEK_END) == 0)
            {
                long size = ftell(file);
                if (size > 0) { capacity = room + (size_t)size + 1; }
                rewind(file);
            }
            clearerr(file);
            errno = 0;
            buffer = malloc(capacity);
            while (buffer)
            {
                size_t read = fread(buffer + used, 1, capacity - used, file);
                used += read;
                if (read == 0) { break; }
                if (used == capacity)
                {
                    char *grown = realloc(buffer, capacity * 2);
                    if (!grown) { free(buffer); buffer = NULL; break; }
                    buffer = grown;
                    capacity *= 2;
                }
            }
            if (ferror(file)) { error = errno ? errno : EIO; }
            (void)fclose(file);
            *length = (int64_t)(used - room);
        }
        chi_blocking_end();
        free(name);
    }
    if (error) { set_status_from_errno(error); free(buffer); return NULL; }
    if (!buffer) { chi_trap("out of memory", 13); }
    return buffer;
}

/* Reads a whole UTF-8 text file; the result is empty when the call fails (check chi_std_status). */
chi_string *chi_fs_read(chi_string *path)
{
    int64_t length;
    char *buffer = read_whole_file(path, chi_text_room, &length);
    if (!buffer) { return chi_string_new("", 0); }
    chi_string *text = chi_string_adopt(buffer, length);
    if (text) { return text; }
    chi_set_status(status_other, "the file isn't UTF-8 text; read it with fs.readBytes");
    return chi_string_new("", 0);
}

chi_list *chi_fs_read_bytes(chi_string *path)
{
    int64_t length;
    char *buffer = read_whole_file(path, 0, &length);
    if (!buffer) { return chi_bytes_new("", 0); }
    return chi_bytes_adopt((unsigned char *)buffer, length);
}

static int64_t write_file(chi_string *path, const char *bytes, int64_t length, const char *mode)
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
        if (length > 0 && fwrite(bytes, 1, (size_t)length, file) != (size_t)length) { error = errno ? errno : EIO; }
        if (fclose(file) != 0 && !error) { error = errno ? errno : EIO; }
    }
    chi_blocking_end();
    free(name);
    if (error) { set_status_from_errno(error); }
    return last_status;
}
int64_t chi_fs_write(chi_string *path, chi_string *text) { return write_file(path, text->bytes, text->byte_length, "wb"); }
int64_t chi_fs_append(chi_string *path, chi_string *text) { return write_file(path, text->bytes, text->byte_length, "ab"); }
int64_t chi_fs_write_bytes(chi_string *path, chi_list *bytes) { return write_file(path, chi_list_data(bytes), chi_list_length(bytes), "wb"); }
int64_t chi_fs_append_bytes(chi_string *path, chi_list *bytes) { return write_file(path, chi_list_data(bytes), chi_list_length(bytes), "ab"); }

static int is_directory(const char *path);

/* A directory isn't a file, though Linux and macOS open one for reading. */
int32_t chi_fs_exists(chi_string *path)
{
    char *name = copy_path(path);
    if (!name) { return 0; }
    FILE *file = is_directory(name) ? NULL : open_file(name, "rb");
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
    chi_string *line = chi_string_of_utf8(buffer, (int64_t)length);
    free(buffer);
    if (line) { return line; }
    chi_set_status(status_other, "the line isn't UTF-8 text");
    return chi_string_new("", 0);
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
/* Input that isn't typed at a console arrives as it is on Windows too: text mode would drop the
   carriage returns that a count of bytes includes. */
static void prepare_input(void)
{
#ifdef _WIN32
    if (!_isatty(_fileno(stdin))) { (void)_setmode(_fileno(stdin), _O_BINARY); }
#endif
    (void)fflush(stdout);
}
chi_string *chi_io_read_line(void)
{
    prepare_input();
    return chi_file_read_line((int64_t)(intptr_t)stdin);
}
chi_list *chi_io_read_bytes(int64_t count)
{
    prepare_input();
    /* It grows as bytes arrive, so a large count alone doesn't take memory. */
    size_t wanted = count < 0 ? 0 : (size_t)count, length = 0, capacity = wanted < 65536 ? wanted : 65536;
    char *buffer = malloc(capacity + 1);
    if (!buffer) { chi_trap("out of memory", 13); }
    chi_blocking_begin();
    while (length < wanted)
    {
        if (length == capacity)
        {
            capacity = wanted - capacity < capacity ? wanted : capacity * 2;
            char *grown = realloc(buffer, capacity + 1);
            if (!grown) { break; }
            buffer = grown;
        }
        size_t read = fread(buffer + length, 1, capacity - length, stdin);
        if (read == 0) { break; }
        length += read;
    }
    chi_blocking_end();
    chi_list *bytes = chi_bytes_new(buffer, (int64_t)length);
    free(buffer);
    return bytes;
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
    /* In whole seconds and the rest, so a large count keeps its nanoseconds. */
    int64_t seconds = counter.QuadPart / frequency.QuadPart, rest = counter.QuadPart % frequency.QuadPart;
    return seconds * 1000000000LL + rest * 1000000000LL / frequency.QuadPart;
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
    return chi_string_new_lossy(value, (int64_t)strlen(value));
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
    return chi_string_new_lossy(buffer, (int64_t)strlen(buffer));
#elif defined(__wasi__)
    /* WASI doesn't say where the module is; hosts pass its name or path as argv[0]. */
    const char *name = chi_runtime_program_name();
    return name ? chi_string_new_lossy(name, (int64_t)strlen(name)) : chi_string_new("", 0);
#else
    char buffer[4096];
    ssize_t length = readlink("/proc/self/exe", buffer, sizeof buffer - 1);
    if (length < 0) { return chi_string_new("", 0); }
    return chi_string_new_lossy(buffer, (int64_t)length);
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

/* std.fs directories and file management. Names are collected while other tasks run and become
   Chimera strings only after the baton is back, since objects are created by the running task. */
#ifdef _WIN32
static void set_status_from_windows(DWORD error)
{
    set_status_from_errno(error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND || error == ERROR_INVALID_NAME || error == ERROR_BAD_NETPATH ? ENOENT :
        error == ERROR_ACCESS_DENIED ? EACCES : error == ERROR_ALREADY_EXISTS || error == ERROR_FILE_EXISTS ? EEXIST :
        error == ERROR_DIR_NOT_EMPTY ? ENOTEMPTY : error == ERROR_SHARING_VIOLATION || error == ERROR_LOCK_VIOLATION ? EBUSY :
        error == ERROR_DIRECTORY ? ENOTDIR : EIO);
}
static wchar_t *wide_text(const char *text)
{
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, NULL, 0);
    if (count <= 0) { return NULL; }
    wchar_t *wide = malloc((size_t)count * sizeof(wchar_t));
    if (!wide) { chi_trap("out of memory", 13); }
    (void)MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, wide, count);
    return wide;
}
static char *narrow_text(const wchar_t *text)
{
    int bytes = WideCharToMultiByte(CP_UTF8, 0, text, -1, NULL, 0, NULL, NULL);
    char *utf8 = malloc(bytes > 0 ? (size_t)bytes : 1);
    if (!utf8) { chi_trap("out of memory", 13); }
    if (bytes <= 0) { utf8[0] = 0; return utf8; }
    (void)WideCharToMultiByte(CP_UTF8, 0, text, -1, utf8, bytes, NULL, NULL);
    return utf8;
}
/* `directory\*` for FindFirstFileW. */
static wchar_t *wide_pattern(const wchar_t *directory)
{
    size_t length = wcslen(directory);
    wchar_t *pattern = malloc((length + 3) * sizeof(wchar_t));
    if (!pattern) { chi_trap("out of memory", 13); }
    memcpy(pattern, directory, length * sizeof(wchar_t));
    if (length > 0 && directory[length - 1] != L'\\' && directory[length - 1] != L'/') { pattern[length++] = L'\\'; }
    pattern[length++] = L'*';
    pattern[length] = 0;
    return pattern;
}
static wchar_t *wide_child(const wchar_t *directory, const wchar_t *name)
{
    size_t length = wcslen(directory), extra = wcslen(name);
    wchar_t *path = malloc((length + extra + 2) * sizeof(wchar_t));
    if (!path) { chi_trap("out of memory", 13); }
    memcpy(path, directory, length * sizeof(wchar_t));
    if (length > 0 && directory[length - 1] != L'\\' && directory[length - 1] != L'/') { path[length++] = L'\\'; }
    memcpy(path + length, name, (extra + 1) * sizeof(wchar_t));
    return path;
}
static int dot_entry(const wchar_t *name) { return name[0] == L'.' && (name[1] == 0 || (name[1] == L'.' && name[2] == 0)); }
#else
static char *child_path(const char *directory, const char *name)
{
    size_t length = strlen(directory), extra = strlen(name);
    char *path = malloc(length + extra + 2);
    if (!path) { chi_trap("out of memory", 13); }
    memcpy(path, directory, length);
    if (length > 0 && directory[length - 1] != '/') { path[length++] = '/'; }
    memcpy(path + length, name, extra + 1);
    return path;
}
static int dot_entry(const char *name) { return name[0] == '.' && (name[1] == 0 || (name[1] == '.' && name[2] == 0)); }
#endif

static int compare_names(const void *left, const void *right) { return strcmp(*(char *const *)left, *(char *const *)right); }

/* The entry names of a directory, sorted by their UTF-8 bytes, without `.` and `..`. */
chi_list *chi_fs_list(chi_string *path)
{
    char *name = copy_path(path);
    last_status = status_ok;
    chi_list *result = chi_list_new((int64_t)sizeof(chi_string *), chi_string_value_retain, chi_string_value_release);
    if (!name) { set_status_from_errno(ENOENT); return result; }
    char **names = NULL;
    size_t count = 0, capacity = 0;
    int failed = 0;
    chi_blocking_begin();
#ifdef _WIN32
    wchar_t *wide = wide_text(name);
    if (!wide) { failed = 1; set_status_from_errno(ENOENT); }
    else
    {
        wchar_t *pattern = wide_pattern(wide);
        WIN32_FIND_DATAW entry;
        HANDLE search = FindFirstFileExW(pattern, FindExInfoBasic, &entry, FindExSearchNameMatch, NULL, 0);
        DWORD attributes = GetFileAttributesW(wide);
        if (search == INVALID_HANDLE_VALUE)
        {
            failed = 1;
            if (attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY)) { set_status_from_errno(ENOTDIR); }
            else { set_status_from_windows(GetLastError()); }
        }
        else
        {
            do
            {
                if (dot_entry(entry.cFileName)) { continue; }
                if (count == capacity)
                {
                    capacity = capacity ? capacity * 2 : 16;
                    char **grown = realloc(names, capacity * sizeof(char *));
                    if (!grown) { chi_trap("out of memory", 13); }
                    names = grown;
                }
                names[count++] = narrow_text(entry.cFileName);
            } while (FindNextFileW(search, &entry));
            (void)FindClose(search);
        }
        free(pattern);
        free(wide);
    }
#else
    DIR *directory = opendir(name);
    if (!directory) { failed = 1; set_status_from_errno(errno); }
    else
    {
        struct dirent *entry;
        while ((entry = readdir(directory)) != NULL)
        {
            if (dot_entry(entry->d_name)) { continue; }
            if (count == capacity)
            {
                capacity = capacity ? capacity * 2 : 16;
                char **grown = realloc(names, capacity * sizeof(char *));
                if (!grown) { chi_trap("out of memory", 13); }
                names = grown;
            }
            size_t length = strlen(entry->d_name);
            names[count] = malloc(length + 1);
            if (!names[count]) { chi_trap("out of memory", 13); }
            memcpy(names[count++], entry->d_name, length + 1);
        }
        (void)closedir(directory);
    }
#endif
    chi_blocking_end();
    free(name);
    if (!failed && count > 1) { qsort(names, count, sizeof(char *), compare_names); }
    for (size_t i = 0; i < count; i++)
    {
        chi_string *item = chi_string_new_lossy(names[i], (int64_t)strlen(names[i]));
        chi_list_push(&result, &item);
        chi_release(item);
        free(names[i]);
    }
    free(names);
    return result;
}

static int is_directory(const char *path)
{
#ifdef _WIN32
    wchar_t *wide = wide_text(path);
    if (!wide) { return 0; }
    DWORD attributes = GetFileAttributesW(wide);
    free(wide);
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
#else
    struct stat information;
    return stat(path, &information) == 0 && S_ISDIR(information.st_mode);
#endif
}

int32_t chi_fs_is_directory(chi_string *path)
{
    char *name = copy_path(path);
    if (!name) { return 0; }
    int result = is_directory(name);
    free(name);
    return result;
}

/* Creates a directory and any missing parents; an existing directory is fine. */
static int make_directory(const char *path)
{
#ifdef _WIN32
    wchar_t *wide = wide_text(path);
    if (!wide) { errno = ENOENT; return -1; }
    BOOL made = CreateDirectoryW(wide, NULL);
    DWORD error = made ? 0 : GetLastError();
    free(wide);
    if (made || (error == ERROR_ALREADY_EXISTS && is_directory(path))) { return 0; }
    set_status_from_windows(error);
    return -1;
#else
    if (mkdir(path, 0777) == 0 || (errno == EEXIST && is_directory(path))) { return 0; }
    set_status_from_errno(errno);
    return -1;
#endif
}
int64_t chi_fs_create_directory(chi_string *path)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name || name[0] == 0) { free(name); set_status_from_errno(ENOENT); return last_status; }
    chi_blocking_begin();
    size_t length = strlen(name);
    while (length > 1 && (name[length - 1] == '/' || name[length - 1] == '\\')) { name[--length] = 0; }
    /* Parents first; a prefix that can't be made but already is a directory (a drive, for example) is fine. */
    for (size_t i = 1; i < length; i++)
    {
        if (name[i] != '/' && name[i] != '\\') { continue; }
        char saved = name[i];
        name[i] = 0;
        if (!is_directory(name)) { last_status = status_ok; (void)make_directory(name); }
        name[i] = saved;
    }
    last_status = status_ok;
    (void)make_directory(name);
    chi_blocking_end();
    free(name);
    return last_status;
}

/* Deletes a directory; with `recursive`, its contents first. Links are removed, never followed. */
#ifdef _WIN32
static int remove_tree(const wchar_t *path)
{
    wchar_t *pattern = wide_pattern(path);
    WIN32_FIND_DATAW entry;
    HANDLE search = FindFirstFileExW(pattern, FindExInfoBasic, &entry, FindExSearchNameMatch, NULL, 0);
    free(pattern);
    int result = 0;
    if (search != INVALID_HANDLE_VALUE)
    {
        do
        {
            if (dot_entry(entry.cFileName)) { continue; }
            wchar_t *child = wide_child(path, entry.cFileName);
            DWORD attributes = entry.dwFileAttributes;
            if (attributes & FILE_ATTRIBUTE_READONLY) { (void)SetFileAttributesW(child, attributes & ~FILE_ATTRIBUTE_READONLY); }
            BOOL removed;
            if ((attributes & FILE_ATTRIBUTE_DIRECTORY) && !(attributes & FILE_ATTRIBUTE_REPARSE_POINT)) { removed = remove_tree(child) == 0; }
            else if (attributes & FILE_ATTRIBUTE_DIRECTORY) { removed = RemoveDirectoryW(child); }
            else { removed = DeleteFileW(child); }
            if (!removed && result == 0) { result = -1; set_status_from_windows(GetLastError()); }
            free(child);
        } while (result == 0 && FindNextFileW(search, &entry));
        (void)FindClose(search);
    }
    if (result == 0 && !RemoveDirectoryW(path)) { result = -1; set_status_from_windows(GetLastError()); }
    return result;
}
#else
static int remove_tree(const char *path)
{
    DIR *directory = opendir(path);
    if (!directory) { set_status_from_errno(errno); return -1; }
    int result = 0;
    struct dirent *entry;
    while (result == 0 && (entry = readdir(directory)) != NULL)
    {
        if (dot_entry(entry->d_name)) { continue; }
        char *child = child_path(path, entry->d_name);
        struct stat information;
        if (lstat(child, &information) != 0) { result = -1; set_status_from_errno(errno); }
        else if (S_ISDIR(information.st_mode)) { result = remove_tree(child); }
        else if (unlink(child) != 0) { result = -1; set_status_from_errno(errno); }
        free(child);
    }
    (void)closedir(directory);
    if (result == 0 && rmdir(path) != 0) { result = -1; set_status_from_errno(errno); }
    return result;
}
#endif
int64_t chi_fs_delete_directory(chi_string *path, int32_t recursive)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name) { set_status_from_errno(ENOENT); return last_status; }
    chi_blocking_begin();
#ifdef _WIN32
    wchar_t *wide = wide_text(name);
    DWORD attributes = wide ? GetFileAttributesW(wide) : INVALID_FILE_ATTRIBUTES;
    if (!wide || attributes == INVALID_FILE_ATTRIBUTES) { set_status_from_errno(ENOENT); }
    else if (!(attributes & FILE_ATTRIBUTE_DIRECTORY)) { set_status_from_errno(ENOTDIR); }
    else if (recursive && !(attributes & FILE_ATTRIBUTE_REPARSE_POINT)) { (void)remove_tree(wide); }
    else if (!RemoveDirectoryW(wide)) { set_status_from_windows(GetLastError()); }
    free(wide);
#else
    struct stat information;
    if (lstat(name, &information) != 0) { set_status_from_errno(errno); }
    else if (!S_ISDIR(information.st_mode)) { set_status_from_errno(ENOTDIR); }
    else if (recursive) { (void)remove_tree(name); }
    else if (rmdir(name) != 0) { set_status_from_errno(errno); }
#endif
    chi_blocking_end();
    free(name);
    return last_status;
}

/* Moves a file or directory, replacing a file at the destination. */
int64_t chi_fs_rename(chi_string *path, chi_string *destination)
{
    char *from = copy_path(path), *to = copy_path(destination);
    last_status = status_ok;
    if (!from || !to) { free(from); free(to); set_status_from_errno(ENOENT); return last_status; }
    chi_blocking_begin();
#ifdef _WIN32
    wchar_t *wide_from = wide_text(from), *wide_to = wide_text(to);
    if (!wide_from || !wide_to) { set_status_from_errno(ENOENT); }
    else if (!MoveFileExW(wide_from, wide_to, MOVEFILE_REPLACE_EXISTING | MOVEFILE_COPY_ALLOWED)) { set_status_from_windows(GetLastError()); }
    free(wide_from);
    free(wide_to);
#else
    if (rename(from, to) != 0) { set_status_from_errno(errno); }
#endif
    chi_blocking_end();
    free(from);
    free(to);
    return last_status;
}

/* Copies a file's bytes, replacing the destination. */
int64_t chi_fs_copy(chi_string *path, chi_string *destination)
{
    char *from = copy_path(path), *to = copy_path(destination);
    last_status = status_ok;
    if (!from || !to) { free(from); free(to); set_status_from_errno(ENOENT); return last_status; }
    chi_blocking_begin();
#ifdef _WIN32
    wchar_t *wide_from = wide_text(from), *wide_to = wide_text(to);
    if (!wide_from || !wide_to) { set_status_from_errno(ENOENT); }
    else if (is_directory(from)) { set_status_from_errno(EISDIR); }
    else if (!CopyFileW(wide_from, wide_to, FALSE)) { set_status_from_windows(GetLastError()); }
    free(wide_from);
    free(wide_to);
#else
    int source = open(from, O_RDONLY | O_CLOEXEC);
    struct stat information;
    if (source < 0) { set_status_from_errno(errno); }
    else if (fstat(source, &information) != 0) { set_status_from_errno(errno); }
    else if (S_ISDIR(information.st_mode)) { set_status_from_errno(EISDIR); }
    else
    {
        int target = open(to, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, information.st_mode & 0777);
        if (target < 0) { set_status_from_errno(errno); }
        else
        {
            char buffer[65536];
            ssize_t read_count;
            while ((read_count = read(source, buffer, sizeof buffer)) > 0)
            {
                for (ssize_t written = 0; written < read_count;)
                {
                    ssize_t step = write(target, buffer + written, (size_t)(read_count - written));
                    if (step < 0) { if (errno == EINTR) { continue; } read_count = -1; break; }
                    written += step;
                }
                if (read_count < 0) { break; }
            }
            if (read_count < 0) { set_status_from_errno(errno ? errno : EIO); }
            if (close(target) != 0 && last_status == status_ok) { set_status_from_errno(errno); }
        }
    }
    if (source >= 0) { (void)close(source); }
#endif
    chi_blocking_end();
    free(from);
    free(to);
    return last_status;
}

/* A file's size in bytes. */
int64_t chi_fs_size(chi_string *path)
{
    char *name = copy_path(path);
    last_status = status_ok;
    if (!name) { set_status_from_errno(ENOENT); return 0; }
    int64_t size = 0;
#ifdef _WIN32
    wchar_t *wide = wide_text(name);
    WIN32_FILE_ATTRIBUTE_DATA data;
    if (!wide) { set_status_from_errno(ENOENT); }
    else if (!GetFileAttributesExW(wide, GetFileExInfoStandard, &data)) { set_status_from_windows(GetLastError()); }
    else if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) { set_status_from_errno(EISDIR); }
    else { size = (int64_t)(((uint64_t)data.nFileSizeHigh << 32) | data.nFileSizeLow); }
    free(wide);
#else
    struct stat information;
    if (stat(name, &information) != 0) { set_status_from_errno(errno); }
    else if (S_ISDIR(information.st_mode)) { set_status_from_errno(EISDIR); }
    else { size = (int64_t)information.st_size; }
#endif
    free(name);
    return size;
}

#ifdef __wasi__
/* WASI 0.1 has no processes: std.process.run and start fail, saying so. */
static void no_processes(void) { chi_set_status(4, "child processes aren't available in WebAssembly"); }
int64_t chi_process_run(chi_string *program, chi_list *arguments, chi_string *input, chi_string *directory, chi_list *environment)
{
    (void)program; (void)arguments; (void)input; (void)directory; (void)environment;
    no_processes();
    return -1;
}
chi_string *chi_process_output(void) { return chi_string_new("", 0); }
chi_string *chi_process_error_output(void) { return chi_string_new("", 0); }
int64_t chi_child_start(chi_string *program, chi_list *arguments, chi_string *directory, chi_list *environment, int64_t errors)
{
    (void)program; (void)arguments; (void)directory; (void)environment; (void)errors;
    no_processes();
    return 0;
}
int64_t chi_child_id(int64_t handle) { (void)handle; return 0; }
int64_t chi_child_write(int64_t handle, chi_list *bytes) { (void)handle; (void)bytes; no_processes(); return 0; }
void chi_child_close_input(int64_t handle) { (void)handle; }
chi_list *chi_child_read(int64_t handle, int64_t stream, int64_t limit) { (void)handle; (void)stream; (void)limit; no_processes(); return chi_bytes_new("", 0); }
chi_string *chi_child_read_line(int64_t handle, int64_t stream) { (void)handle; (void)stream; no_processes(); return chi_string_new("", 0); }
int64_t chi_child_wait(int64_t handle) { (void)handle; return -1; }
int32_t chi_child_running(int64_t handle) { (void)handle; return 0; }
void chi_child_kill(int64_t handle) { (void)handle; }
void chi_child_free(int64_t handle) { (void)handle; }
#else
/* std.process.run: starts a program with the null device as its input, collects everything it
   writes to its output and error streams, and waits for it to end. The child is started while
   this task holds the baton, so no other task's pipe can leak into it, and waited for without. */
#if defined(_MSC_VER) && !defined(__clang__)
static __declspec(thread) char *captured[2];
static __declspec(thread) size_t captured_length[2];
#else
static _Thread_local char *captured[2];
static _Thread_local size_t captured_length[2];
#endif

typedef struct { char *bytes; size_t length, capacity; } byte_buffer;
static void buffer_append(byte_buffer *buffer, const char *bytes, size_t length)
{
    if (buffer->length + length > buffer->capacity)
    {
        size_t capacity = buffer->capacity ? buffer->capacity : 4096;
        while (capacity < buffer->length + length) { capacity *= 2; }
        char *grown = realloc(buffer->bytes, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        buffer->bytes = grown;
        buffer->capacity = capacity;
    }
    memcpy(buffer->bytes + buffer->length, bytes, length);
    buffer->length += length;
}

#ifdef _WIN32
/* Starts a program that gets these streams, each of which may be NULL, and nothing else that's open here: neither files
   and connections, which it would keep open, nor the pipes of another program that's being started. */
static BOOL start_program(wchar_t *line, DWORD flags, wchar_t *variables, wchar_t *folder, HANDLE input, HANDLE output, HANDLE errors, PROCESS_INFORMATION *process)
{
    HANDLE given[3];
    DWORD count = 0;
    if (input) { given[count++] = input; }
    if (output && output != input) { given[count++] = output; }
    if (errors && errors != output && errors != input) { given[count++] = errors; }
    STARTUPINFOEXW startup = { 0 };
    startup.StartupInfo.cb = sizeof startup;
    startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    startup.StartupInfo.hStdInput = input;
    startup.StartupInfo.hStdOutput = output;
    startup.StartupInfo.hStdError = errors;
    SIZE_T size = 0;
    (void)InitializeProcThreadAttributeList(NULL, 1, 0, &size);
    startup.lpAttributeList = malloc(size);
    if (!startup.lpAttributeList) { chi_trap("out of memory", 13); }
    BOOL started = InitializeProcThreadAttributeList(startup.lpAttributeList, 1, 0, &size);
    if (started)
    {
        started = (count == 0 || UpdateProcThreadAttribute(startup.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, given, count * sizeof(HANDLE), NULL, NULL)) &&
            CreateProcessW(NULL, line, NULL, NULL, count > 0, flags | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT, variables, folder, &startup.StartupInfo, process);
        DWORD error = GetLastError();
        DeleteProcThreadAttributeList(startup.lpAttributeList);
        SetLastError(error);
    }
    free(startup.lpAttributeList);
    return started;
}

/* Quotes one argument so that CommandLineToArgvW and the C runtime read it back unchanged. */
static void append_argument(wchar_t **line, size_t *length, size_t *capacity, const wchar_t *argument)
{
    size_t needed = *length + wcslen(argument) * 2 + 4;
    if (needed > *capacity)
    {
        while (*capacity < needed) { *capacity *= 2; }
        wchar_t *grown = realloc(*line, *capacity * sizeof(wchar_t));
        if (!grown) { chi_trap("out of memory", 13); }
        *line = grown;
    }
    wchar_t *out = *line;
    if (*length > 0) { out[(*length)++] = L' '; }
    if (argument[0] != 0 && !wcspbrk(argument, L" \t\n\v\""))
    {
        for (const wchar_t *c = argument; *c; c++) { out[(*length)++] = *c; }
        return;
    }
    out[(*length)++] = L'"';
    for (const wchar_t *c = argument;; c++)
    {
        size_t backslashes = 0;
        while (*c == L'\\') { backslashes++; c++; }
        if (*c == 0) { while (backslashes--) { out[(*length)++] = L'\\'; out[(*length)++] = L'\\'; } break; }
        if (*c == L'"') { backslashes = backslashes * 2 + 1; }
        while (backslashes--) { out[(*length)++] = L'\\'; }
        out[(*length)++] = *c;
    }
    out[(*length)++] = L'"';
}
/* The length of an entry's name. Windows has hidden entries such as `=C:=C:\folder`, whose names start with `=`. */
static int name_length(const wchar_t *entry)
{
    const wchar_t *end = entry[0] ? wcschr(entry + 1, L'=') : NULL;
    return end ? (int)(end - entry) : (int)wcslen(entry);
}
static int compare_variables(const void *left, const void *right)
{
    const wchar_t *a = *(const wchar_t *const *)left, *b = *(const wchar_t *const *)right;
    return CompareStringOrdinal(a, name_length(a), b, name_length(b), TRUE) - CSTR_EQUAL;
}
/* The environment for a program: this one's with `changes`, each `NAME=value`, or `NAME` for one to leave out.
   NULL when there are none, or, with `*valid` 0, when one isn't text that Windows takes. */
static wchar_t *environment_with(chi_list *changes, int *valid)
{
    int64_t count = chi_list_length(changes);
    if (count == 0) { return NULL; }
    wchar_t **added = calloc((size_t)count, sizeof *added);
    if (!added) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++)
    {
        char *text = copy_path(*(chi_string **)chi_list_at(changes, i));
        added[i] = text ? wide_text(text) : NULL;
        free(text);
        if (!added[i]) { *valid = 0; }
    }
    wchar_t *block = NULL;
    if (*valid)
    {
        wchar_t *present = GetEnvironmentStringsW();
        size_t entries = 0, kept = 0, size = 1;
        for (wchar_t *entry = present; entry && *entry; entry += wcslen(entry) + 1) { entries++; }
        const wchar_t **all = calloc(entries + (size_t)count, sizeof *all);
        if (!all) { chi_trap("out of memory", 13); }
        for (wchar_t *entry = present; entry && *entry; entry += wcslen(entry) + 1)
        {
            int changed = 0;
            for (int64_t i = 0; i < count && !changed; i++) { changed = compare_variables(&entry, &added[i]) == 0; }
            if (!changed) { all[kept++] = entry; }
        }
        for (int64_t i = 0; i < count; i++) { if (added[i][name_length(added[i])] == L'=') { all[kept++] = added[i]; } }
        /* Windows expects them in order. */
        qsort(all, kept, sizeof *all, compare_variables);
        for (size_t i = 0; i < kept; i++) { size += wcslen(all[i]) + 1; }
        block = calloc(size + 1, sizeof *block);
        if (!block) { chi_trap("out of memory", 13); }
        wchar_t *out = block;
        for (size_t i = 0; i < kept; i++) { size_t length = wcslen(all[i]) + 1; memcpy(out, all[i], length * sizeof *out); out += length; }
        free(all);
        if (present) { FreeEnvironmentStringsW(present); }
    }
    for (int64_t i = 0; i < count; i++) { free(added[i]); }
    free(added);
    return block;
}
static void free_environment(wchar_t *block, int64_t count) { (void)count; free(block); }

typedef struct { HANDLE pipe; const char *bytes; size_t length; } pipe_writer;
/* Feeds the program's input from its own thread, so a program that writes before it reads can't deadlock. */
static DWORD WINAPI write_pipe(LPVOID context)
{
    pipe_writer *writer = context;
    for (size_t written = 0; written < writer->length;)
    {
        DWORD step = 0, chunk = writer->length - written > 65536 ? 65536 : (DWORD)(writer->length - written);
        if (!WriteFile(writer->pipe, writer->bytes + written, chunk, &step, NULL) || step == 0) { break; }
        written += step;
    }
    CloseHandle(writer->pipe);
    return 0;
}
typedef struct { HANDLE pipe; byte_buffer buffer; } pipe_reader;
static DWORD WINAPI read_pipe(LPVOID context)
{
    pipe_reader *reader = context;
    char chunk[4096];
    DWORD count;
    while (ReadFile(reader->pipe, chunk, sizeof chunk, &count, NULL) && count > 0) { buffer_append(&reader->buffer, chunk, count); }
    return 0;
}
#else
/* The environment for a program: this one's with `changes`, each `NAME=value`, or `NAME` for one to leave out.
   NULL when there are none, or, with `*valid` 0, when one contains NUL. The changes come first, as copies. */
static char **environment_with(chi_list *changes, int *valid)
{
    int64_t count = chi_list_length(changes);
    if (count == 0) { return NULL; }
    size_t entries = 0, kept = (size_t)count + 1;
    while (environ[entries]) { entries++; }
    /* The copies to free, a NULL, and then what the program gets. */
    char **all = calloc(kept + (size_t)count + entries + 1, sizeof *all);
    if (!all) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++)
    {
        all[i] = copy_path(*(chi_string **)chi_list_at(changes, i));
        if (!all[i]) { *valid = 0; }
        else if (strchr(all[i], '=')) { all[kept++] = all[i]; }
    }
    for (size_t entry = 0; entry < entries && *valid; entry++)
    {
        size_t length = strcspn(environ[entry], "=");
        int changed = 0;
        for (int64_t i = 0; i < count && !changed; i++) { changed = strcspn(all[i], "=") == length && memcmp(all[i], environ[entry], length) == 0; }
        if (!changed) { all[kept++] = environ[entry]; }
    }
    return all;
}
static void free_environment(char **all, int64_t count)
{
    if (!all) { return; }
    for (int64_t i = 0; i < count; i++) { free(all[i]); }
    free(all);
}
#endif

int64_t chi_process_run(chi_string *program, chi_list *arguments, chi_string *input, chi_string *directory, chi_list *environment)
{
    last_status = status_ok;
    for (int i = 0; i < 2; i++) { free(captured[i]); captured[i] = NULL; captured_length[i] = 0; }
    int64_t count = chi_list_length(arguments);
    char **argv = calloc((size_t)count + 2, sizeof(char *));
    if (!argv) { chi_trap("out of memory", 13); }
    argv[0] = copy_path(program);
    int valid = argv[0] != NULL && argv[0][0] != 0;
    for (int64_t i = 0; i < count; i++)
    {
        argv[i + 1] = copy_path(*(chi_string **)chi_list_at(arguments, i));
        if (!argv[i + 1]) { valid = 0; }
    }
#ifdef _WIN32
    wchar_t *variables = environment_with(environment, &valid);
#else
    char **variables = environment_with(environment, &valid);
#endif
    int64_t exit_code = -1;
    byte_buffer output = { 0 }, errors = { 0 };
    char *folder = directory->byte_length > 0 ? copy_path(directory) : NULL;
    int feed = input->byte_length > 0;
    if (!valid)
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the program name can't be empty, and no part of the command or its environment can contain NUL characters");
    }
    else if (directory->byte_length > 0 && (!folder || !is_directory(folder)))
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the working directory doesn't exist");
    }
    else
    {
#ifdef _WIN32
        size_t length = 0, capacity = 256;
        wchar_t *line = malloc(capacity * sizeof(wchar_t));
        if (!line) { chi_trap("out of memory", 13); }
        int converted = 1;
        for (int64_t i = 0; i <= count && converted; i++)
        {
            wchar_t *wide = wide_text(argv[i]);
            if (!wide) { converted = 0; break; }
            append_argument(&line, &length, &capacity, wide);
            free(wide);
        }
        line[length] = 0;
        wchar_t *wide_folder = folder ? wide_text(folder) : NULL;
        SECURITY_ATTRIBUTES inherit = { sizeof inherit, NULL, TRUE };
        HANDLE output_read = NULL, output_write = NULL, error_read = NULL, error_write = NULL, input_read = NULL, input_write = NULL;
        HANDLE nothing = feed ? INVALID_HANDLE_VALUE : CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &inherit, OPEN_EXISTING, 0, NULL);
        PROCESS_INFORMATION process = { 0 };
        BOOL started = converted && (feed || nothing != INVALID_HANDLE_VALUE) && CreatePipe(&output_read, &output_write, &inherit, 0) && CreatePipe(&error_read, &error_write, &inherit, 0) &&
            SetHandleInformation(output_read, HANDLE_FLAG_INHERIT, 0) && SetHandleInformation(error_read, HANDLE_FLAG_INHERIT, 0) &&
            (!feed || (CreatePipe(&input_read, &input_write, &inherit, 0) && SetHandleInformation(input_write, HANDLE_FLAG_INHERIT, 0)));
        if (started) { started = start_program(line, CREATE_NO_WINDOW, variables, wide_folder, feed ? input_read : nothing, output_write, error_write, &process); }
        DWORD failure = started ? 0 : GetLastError();
        if (output_write) { CloseHandle(output_write); }
        if (error_write) { CloseHandle(error_write); }
        if (input_read) { CloseHandle(input_read); }
        if (nothing != INVALID_HANDLE_VALUE) { CloseHandle(nothing); }
        if (!started && input_write) { CloseHandle(input_write); input_write = NULL; }
        free(line);
        free(wide_folder);
        if (!started)
        {
            if (!converted) { set_status_from_errno(ENOENT); }
            else { set_status_from_windows(failure); }
        }
        else
        {
            chi_blocking_begin();
            pipe_writer writer = { input_write, input->bytes, (size_t)input->byte_length };
            HANDLE feeder = input_write ? CreateThread(NULL, 0, write_pipe, &writer, 0, NULL) : NULL;
            if (input_write && !feeder) { (void)write_pipe(&writer); }
            pipe_reader error_reader = { error_read, { 0 } };
            HANDLE thread = CreateThread(NULL, 0, read_pipe, &error_reader, 0, NULL);
            pipe_reader output_reader = { output_read, { 0 } };
            (void)read_pipe(&output_reader);
            if (thread) { (void)WaitForSingleObject(thread, INFINITE); CloseHandle(thread); }
            else { (void)read_pipe(&error_reader); }
            if (feeder) { (void)WaitForSingleObject(feeder, INFINITE); CloseHandle(feeder); }
            (void)WaitForSingleObject(process.hProcess, INFINITE);
            DWORD code = 0;
            (void)GetExitCodeProcess(process.hProcess, &code);
            exit_code = (int64_t)(int32_t)code;
            CloseHandle(process.hProcess);
            CloseHandle(process.hThread);
            chi_blocking_end();
            output = output_reader.buffer;
            errors = error_reader.buffer;
        }
        if (output_read) { CloseHandle(output_read); }
        if (error_read) { CloseHandle(error_read); }
#else
        int output_pipe[2] = { -1, -1 }, error_pipe[2] = { -1, -1 }, input_pipe[2] = { -1, -1 };
        int error = 0;
        if (pipe(output_pipe) != 0 || pipe(error_pipe) != 0 || (feed && pipe(input_pipe) != 0)) { error = errno; }
        for (int i = 0; i < 2 && !error; i++)
        {
            (void)fcntl(output_pipe[i], F_SETFD, FD_CLOEXEC);
            (void)fcntl(error_pipe[i], F_SETFD, FD_CLOEXEC);
            if (feed) { (void)fcntl(input_pipe[i], F_SETFD, FD_CLOEXEC); }
        }
        if (feed && !error)
        {
            /* A program that exits without reading all its input mustn't end this one with SIGPIPE. */
            static int ignoring_broken_pipes;
            if (!ignoring_broken_pipes) { (void)signal(SIGPIPE, SIG_IGN); ignoring_broken_pipes = 1; }
            (void)fcntl(input_pipe[1], F_SETFL, fcntl(input_pipe[1], F_GETFL) | O_NONBLOCK);
        }
        pid_t child = 0;
        if (!error)
        {
            posix_spawn_file_actions_t actions;
            (void)posix_spawn_file_actions_init(&actions);
            if (feed) { (void)posix_spawn_file_actions_adddup2(&actions, input_pipe[0], 0); }
            else { (void)posix_spawn_file_actions_addopen(&actions, 0, "/dev/null", O_RDONLY, 0); }
            if (folder) { (void)posix_spawn_file_actions_addchdir_np(&actions, folder); }
            (void)posix_spawn_file_actions_adddup2(&actions, output_pipe[1], 1);
            (void)posix_spawn_file_actions_adddup2(&actions, error_pipe[1], 2);
            error = posix_spawnp(&child, argv[0], &actions, NULL, argv, variables ? variables + chi_list_length(environment) + 1 : environ);
            (void)posix_spawn_file_actions_destroy(&actions);
        }
        if (output_pipe[1] >= 0) { (void)close(output_pipe[1]); }
        if (error_pipe[1] >= 0) { (void)close(error_pipe[1]); }
        if (input_pipe[0] >= 0) { (void)close(input_pipe[0]); }
        if (error && input_pipe[1] >= 0) { (void)close(input_pipe[1]); input_pipe[1] = -1; }
        if (error) { set_status_from_errno(error); }
        else
        {
            chi_blocking_begin();
            struct pollfd streams[3] = { { output_pipe[0], POLLIN, 0 }, { error_pipe[0], POLLIN, 0 }, { input_pipe[1], POLLOUT, 0 } };
            byte_buffer *targets[2] = { &output, &errors };
            int open_streams = 2;
            size_t fed = 0;
            char chunk[4096];
            while (open_streams > 0)
            {
                if (poll(streams, 3, -1) < 0) { if (errno == EINTR) { continue; } break; }
                for (int i = 0; i < 2; i++)
                {
                    if (streams[i].fd < 0 || !(streams[i].revents & (POLLIN | POLLHUP | POLLERR))) { continue; }
                    ssize_t read_count = read(streams[i].fd, chunk, sizeof chunk);
                    if (read_count > 0) { buffer_append(targets[i], chunk, (size_t)read_count); }
                    else if (read_count == 0 || errno != EINTR) { streams[i].fd = -1; open_streams--; }
                }
                if (streams[2].fd >= 0 && (streams[2].revents & (POLLOUT | POLLHUP | POLLERR)))
                {
                    ssize_t step = write(streams[2].fd, input->bytes + fed, (size_t)input->byte_length - fed);
                    if (step > 0) { fed += (size_t)step; }
                    if (fed == (size_t)input->byte_length || (step < 0 && errno != EAGAIN && errno != EINTR))
                    {
                        (void)close(streams[2].fd);
                        streams[2].fd = -1;
                        input_pipe[1] = -1;
                    }
                }
            }
            if (input_pipe[1] >= 0) { (void)close(input_pipe[1]); input_pipe[1] = -1; }
            int status = 0;
            while (waitpid(child, &status, 0) < 0 && errno == EINTR) { }
            exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : WIFSIGNALED(status) ? 128 + WTERMSIG(status) : -1;
            chi_blocking_end();
        }
        if (output_pipe[0] >= 0) { (void)close(output_pipe[0]); }
        if (error_pipe[0] >= 0) { (void)close(error_pipe[0]); }
#endif
    }
    for (int64_t i = 0; i <= count; i++) { free(argv[i]); }
    free(argv);
    free(folder);
    free_environment(variables, chi_list_length(environment));
    captured[0] = output.bytes;
    captured_length[0] = output.length;
    captured[1] = errors.bytes;
    captured_length[1] = errors.length;
    return exit_code;
}
static chi_string *take_captured(int index)
{
    chi_string *text = chi_string_new_lossy(captured[index] ? captured[index] : "", (int64_t)captured_length[index]);
    free(captured[index]);
    captured[index] = NULL;
    captured_length[index] = 0;
    return text;
}
chi_string *chi_process_output(void) { return take_captured(0); }
chi_string *chi_process_error_output(void) { return take_captured(1); }

/* std.process.start: a program running alongside this one, with pipes to its input and output.
   Reading and writing wait without the task baton; its error output can go to this program's,
   be merged into its output, be kept for reading, or be thrown away. An attached one, for
   runAttached, has this program's own input and output instead of pipes. */
enum { errors_inherit = 0, errors_merge = 1, errors_capture = 2, errors_discard = 3, attached = 4 };

#ifdef _WIN32
/* One of this program's standard streams, as an inheritable copy (it may be a pipe that isn't), or
   NULL when there is none. */
static HANDLE inheritable_stream(DWORD stream)
{
    HANDLE own = GetStdHandle(stream), copy = NULL;
    if (own && own != INVALID_HANDLE_VALUE && !DuplicateHandle(GetCurrentProcess(), own, GetCurrentProcess(), &copy, 0, TRUE, DUPLICATE_SAME_ACCESS)) { return NULL; }
    return copy;
}
#endif

typedef struct
{
#ifdef _WIN32
    HANDLE process, input, streams[2];
#else
    pid_t pid;
    int input, streams[2];
#endif
    int64_t id;
    byte_buffer pending[2];
    int finished;
    int64_t exit_code;
} child_process;

int64_t chi_child_start(chi_string *program, chi_list *arguments, chi_string *directory, chi_list *environment, int64_t errors)
{
    last_status = status_ok;
    int64_t count = chi_list_length(arguments);
    char **argv = calloc((size_t)count + 2, sizeof(char *));
    if (!argv) { chi_trap("out of memory", 13); }
    argv[0] = copy_path(program);
    int valid = argv[0] != NULL && argv[0][0] != 0;
    for (int64_t i = 0; i < count; i++)
    {
        argv[i + 1] = copy_path(*(chi_string **)chi_list_at(arguments, i));
        if (!argv[i + 1]) { valid = 0; }
    }
#ifdef _WIN32
    wchar_t *variables = environment_with(environment, &valid);
#else
    char **variables = environment_with(environment, &valid);
#endif
    char *folder = directory->byte_length > 0 ? copy_path(directory) : NULL;
    child_process *child = NULL;
    if (!valid)
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the program name can't be empty, and no part of the command or its environment can contain NUL characters");
    }
    else if (directory->byte_length > 0 && (!folder || !is_directory(folder)))
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the working directory doesn't exist");
    }
    else
    {
        child = calloc(1, sizeof *child);
        if (!child) { chi_trap("out of memory", 13); }
        /* What this program has written comes before what an attached one writes. */
        if (errors == attached) { chi_flush_output(); }
#ifdef _WIN32
        size_t length = 0, capacity = 256;
        wchar_t *line = malloc(capacity * sizeof(wchar_t));
        if (!line) { chi_trap("out of memory", 13); }
        int converted = 1;
        for (int64_t i = 0; i <= count && converted; i++)
        {
            wchar_t *wide = wide_text(argv[i]);
            if (!wide) { converted = 0; break; }
            append_argument(&line, &length, &capacity, wide);
            free(wide);
        }
        line[length] = 0;
        wchar_t *wide_folder = folder ? wide_text(folder) : NULL;
        SECURITY_ATTRIBUTES inherit = { sizeof inherit, NULL, TRUE };
        HANDLE input_read = NULL, input_write = NULL, output_read = NULL, output_write = NULL, error_read = NULL, error_write = NULL;
        BOOL ready = converted;
        if (ready && errors == attached)
        {
            input_read = inheritable_stream(STD_INPUT_HANDLE);
            output_write = inheritable_stream(STD_OUTPUT_HANDLE);
            error_write = inheritable_stream(STD_ERROR_HANDLE);
        }
        else if (ready)
        {
            ready = CreatePipe(&input_read, &input_write, &inherit, 0) && SetHandleInformation(input_write, HANDLE_FLAG_INHERIT, 0) &&
                CreatePipe(&output_read, &output_write, &inherit, 0) && SetHandleInformation(output_read, HANDLE_FLAG_INHERIT, 0);
        }
        if (ready && errors == errors_capture) { ready = CreatePipe(&error_read, &error_write, &inherit, 0) && SetHandleInformation(error_read, HANDLE_FLAG_INHERIT, 0); }
        else if (ready && errors == errors_discard)
        {
            error_write = CreateFileW(L"NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, &inherit, OPEN_EXISTING, 0, NULL);
            ready = error_write != INVALID_HANDLE_VALUE;
            if (!ready) { error_write = NULL; }
        }
        else if (ready && errors == errors_inherit) { error_write = inheritable_stream(STD_ERROR_HANDLE); }
        PROCESS_INFORMATION process = { 0 };
        BOOL started = FALSE;
        if (ready)
        {
            /* An attached program has the console of this one, if there is one. */
            started = start_program(line, errors == attached ? 0 : CREATE_NO_WINDOW, variables, wide_folder,
                input_read, output_write, errors == errors_merge ? output_write : error_write, &process);
        }
        DWORD failure = started ? 0 : GetLastError();
        if (input_read) { CloseHandle(input_read); }
        if (output_write) { CloseHandle(output_write); }
        if (error_write) { CloseHandle(error_write); }
        free(line);
        free(wide_folder);
        if (!started)
        {
            if (input_write) { CloseHandle(input_write); }
            if (output_read) { CloseHandle(output_read); }
            if (error_read) { CloseHandle(error_read); }
            free(child);
            child = NULL;
            if (!converted) { set_status_from_errno(ENOENT); } else { set_status_from_windows(failure); }
        }
        else
        {
            CloseHandle(process.hThread);
            child->process = process.hProcess;
            child->id = process.dwProcessId;
            child->input = input_write;
            child->streams[0] = output_read;
            child->streams[1] = error_read;
        }
#else
        int input_pipe[2] = { -1, -1 }, output_pipe[2] = { -1, -1 }, error_pipe[2] = { -1, -1 };
        int error = 0;
        if (errors != attached && (pipe(input_pipe) != 0 || pipe(output_pipe) != 0 || (errors == errors_capture && pipe(error_pipe) != 0))) { error = errno; }
        for (int i = 0; i < 2 && !error && errors != attached; i++)
        {
            (void)fcntl(input_pipe[i], F_SETFD, FD_CLOEXEC);
            (void)fcntl(output_pipe[i], F_SETFD, FD_CLOEXEC);
            if (errors == errors_capture) { (void)fcntl(error_pipe[i], F_SETFD, FD_CLOEXEC); }
        }
        /* Writing to a program that stopped reading is an error to report, not a reason to quit. */
        static int ignoring_broken_pipes;
        if (!ignoring_broken_pipes) { (void)signal(SIGPIPE, SIG_IGN); ignoring_broken_pipes = 1; }
        pid_t pid = 0;
        if (!error)
        {
            posix_spawn_file_actions_t actions;
            (void)posix_spawn_file_actions_init(&actions);
            if (errors != attached)
            {
                (void)posix_spawn_file_actions_adddup2(&actions, input_pipe[0], 0);
                (void)posix_spawn_file_actions_adddup2(&actions, output_pipe[1], 1);
            }
            if (errors == errors_merge) { (void)posix_spawn_file_actions_adddup2(&actions, output_pipe[1], 2); }
            else if (errors == errors_capture) { (void)posix_spawn_file_actions_adddup2(&actions, error_pipe[1], 2); }
            else if (errors == errors_discard) { (void)posix_spawn_file_actions_addopen(&actions, 2, "/dev/null", O_WRONLY, 0); }
            if (folder) { (void)posix_spawn_file_actions_addchdir_np(&actions, folder); }
            error = posix_spawnp(&pid, argv[0], &actions, NULL, argv, variables ? variables + chi_list_length(environment) + 1 : environ);
            (void)posix_spawn_file_actions_destroy(&actions);
        }
        if (input_pipe[0] >= 0) { (void)close(input_pipe[0]); }
        if (output_pipe[1] >= 0) { (void)close(output_pipe[1]); }
        if (error_pipe[1] >= 0) { (void)close(error_pipe[1]); }
        if (error)
        {
            if (input_pipe[1] >= 0) { (void)close(input_pipe[1]); }
            if (output_pipe[0] >= 0) { (void)close(output_pipe[0]); }
            if (error_pipe[0] >= 0) { (void)close(error_pipe[0]); }
            free(child);
            child = NULL;
            set_status_from_errno(error);
        }
        else
        {
            child->pid = pid;
            child->id = pid;
            child->input = input_pipe[1];
            child->streams[0] = output_pipe[0];
            child->streams[1] = error_pipe[0];
        }
#endif
    }
    for (int64_t i = 0; i <= count; i++) { free(argv[i]); }
    free(argv);
    free(folder);
    free_environment(variables, chi_list_length(environment));
    return (int64_t)(intptr_t)child;
}

int64_t chi_child_id(int64_t handle) { return ((child_process *)(intptr_t)handle)->id; }

int64_t chi_child_write(int64_t handle, chi_list *bytes)
{
    child_process *child = (child_process *)(intptr_t)handle;
    last_status = status_ok;
#ifdef _WIN32
    int open = child->input != NULL;
#else
    int open = child->input >= 0;
#endif
    if (!open)
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the program's input is closed");
        return 0;
    }
    size_t length = (size_t)chi_list_length(bytes), written = 0;
    char *copy = malloc(length ? length : 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, chi_list_data(bytes), length);
    int failed = 0;
    chi_blocking_begin();
    while (written < length)
    {
#ifdef _WIN32
        DWORD step = 0, chunk = length - written > 65536 ? 65536 : (DWORD)(length - written);
        if (!WriteFile(child->input, copy + written, chunk, &step, NULL) || step == 0) { failed = 1; break; }
#else
        ssize_t step = write(child->input, copy + written, length - written);
        if (step < 0 && errno == EINTR) { continue; }
        if (step <= 0) { failed = 1; break; }
#endif
        written += (size_t)step;
    }
    chi_blocking_end();
    free(copy);
    if (failed)
    {
        last_status = status_other;
        (void)snprintf(last_message, sizeof last_message, "the program stopped reading its input");
        return 0;
    }
    return 1;
}

void chi_child_close_input(int64_t handle)
{
    child_process *child = (child_process *)(intptr_t)handle;
#ifdef _WIN32
    if (child->input) { CloseHandle(child->input); child->input = NULL; }
#else
    if (child->input >= 0) { (void)close(child->input); child->input = -1; }
#endif
}

/* Reads more of a stream into its pending bytes: 1 when some came, 0 at its end, -1 when it
   can't be read (it isn't captured, or failed). */
static int child_fill(child_process *child, int stream)
{
#ifdef _WIN32
    HANDLE pipe = child->streams[stream];
    if (!pipe) { return -1; }
#else
    int pipe = child->streams[stream];
    if (pipe < 0) { return -1; }
#endif
    char chunk[4096];
    chi_blocking_begin();
#ifdef _WIN32
    DWORD count = 0;
    BOOL read = ReadFile(pipe, chunk, sizeof chunk, &count, NULL);
    int result = read && count > 0 ? 1 : (!read && GetLastError() != ERROR_BROKEN_PIPE ? -1 : 0);
#else
    ssize_t count;
    do { count = read(pipe, chunk, sizeof chunk); } while (count < 0 && errno == EINTR);
    int result = count > 0 ? 1 : count == 0 ? 0 : -1;
#endif
    chi_blocking_end();
    if (result > 0) { buffer_append(&child->pending[stream], chunk, (size_t)count); }
    return result;
}

static void child_consume(byte_buffer *buffer, size_t count)
{
    memmove(buffer->bytes, buffer->bytes + count, buffer->length - count);
    buffer->length -= count;
}

/* Up to `limit` bytes of its output (0) or error output (1), waiting for some; empty with
   status 5 at the end. */
chi_list *chi_child_read(int64_t handle, int64_t stream, int64_t limit)
{
    child_process *child = (child_process *)(intptr_t)handle;
    last_status = status_ok;
    byte_buffer *pending = &child->pending[stream ? 1 : 0];
    if (limit <= 0) { limit = 65536; }
    if (pending->length == 0)
    {
        int filled = child_fill(child, stream ? 1 : 0);
        if (filled < 0)
        {
            last_status = status_other;
            (void)snprintf(last_message, sizeof last_message, stream ? "the program's error output isn't captured" : "the program's output can't be read");
            return chi_bytes_new("", 0);
        }
        if (filled == 0) { last_status = status_end; return chi_bytes_new("", 0); }
    }
    size_t count = pending->length < (size_t)limit ? pending->length : (size_t)limit;
    chi_list *bytes = chi_bytes_new(pending->bytes, (int64_t)count);
    child_consume(pending, count);
    return bytes;
}

/* The next line of a stream without its line break, decoded with U+FFFD for bytes that aren't
   UTF-8; status 5 at the end. */
chi_string *chi_child_read_line(int64_t handle, int64_t stream)
{
    child_process *child = (child_process *)(intptr_t)handle;
    last_status = status_ok;
    byte_buffer *pending = &child->pending[stream ? 1 : 0];
    size_t searched = 0;
    int ended = 0;
    for (;;)
    {
        char *end = pending->length > searched ? memchr(pending->bytes + searched, '\n', pending->length - searched) : NULL;
        if (end || ended)
        {
            size_t count = end ? (size_t)(end - pending->bytes) : pending->length;
            size_t line = count > 0 && pending->bytes[count - 1] == '\r' ? count - 1 : count;
            chi_string *text = chi_string_new_lossy(pending->bytes ? pending->bytes : "", (int64_t)line);
            child_consume(pending, end ? count + 1 : count);
            return text;
        }
        searched = pending->length;
        int filled = child_fill(child, stream ? 1 : 0);
        if (filled < 0)
        {
            last_status = status_other;
            (void)snprintf(last_message, sizeof last_message, stream ? "the program's error output isn't captured" : "the program's output can't be read");
            return chi_string_new("", 0);
        }
        if (filled == 0)
        {
            if (pending->length == 0) { last_status = status_end; return chi_string_new("", 0); }
            ended = 1;
        }
    }
}

static void child_finish(child_process *child, int64_t code)
{
    child->finished = 1;
    child->exit_code = code;
}

/* Waits for the program to end, closing its input first, and gives its exit code. */
int64_t chi_child_wait(int64_t handle)
{
    child_process *child = (child_process *)(intptr_t)handle;
    last_status = status_ok;
    chi_child_close_input(handle);
    if (child->finished) { return child->exit_code; }
    chi_blocking_begin();
#ifdef _WIN32
    (void)WaitForSingleObject(child->process, INFINITE);
    DWORD code = 0;
    (void)GetExitCodeProcess(child->process, &code);
    int64_t exit_code = (int64_t)(int32_t)code;
#else
    int status = 0;
    while (waitpid(child->pid, &status, 0) < 0 && errno == EINTR) { }
    int64_t exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : WIFSIGNALED(status) ? 128 + WTERMSIG(status) : -1;
#endif
    chi_blocking_end();
    child_finish(child, exit_code);
    return exit_code;
}

int32_t chi_child_running(int64_t handle)
{
    child_process *child = (child_process *)(intptr_t)handle;
    if (child->finished) { return 0; }
#ifdef _WIN32
    if (WaitForSingleObject(child->process, 0) == WAIT_TIMEOUT) { return 1; }
    DWORD code = 0;
    (void)GetExitCodeProcess(child->process, &code);
    child_finish(child, (int64_t)(int32_t)code);
#else
    int status = 0;
    pid_t done = waitpid(child->pid, &status, WNOHANG);
    if (done == 0) { return 1; }
    child_finish(child, done < 0 ? -1 : WIFEXITED(status) ? WEXITSTATUS(status) : WIFSIGNALED(status) ? 128 + WTERMSIG(status) : -1);
#endif
    return 0;
}

/* Ends the program at once. */
void chi_child_kill(int64_t handle)
{
    child_process *child = (child_process *)(intptr_t)handle;
    if (child->finished) { return; }
#ifdef _WIN32
    (void)TerminateProcess(child->process, 1);
#else
    (void)kill(child->pid, SIGKILL);
#endif
}

/* Runs when the last reference to the child goes away: its pipes close, and the program, if
   still running, carries on by itself. */
void chi_child_free(int64_t handle)
{
    child_process *child = (child_process *)(intptr_t)handle;
    if (!child) { return; }
    chi_child_close_input(handle);
#ifdef _WIN32
    for (int i = 0; i < 2; i++) { if (child->streams[i]) { CloseHandle(child->streams[i]); } }
    CloseHandle(child->process);
#else
    for (int i = 0; i < 2; i++) { if (child->streams[i] >= 0) { (void)close(child->streams[i]); } }
    if (!child->finished) { int status; (void)waitpid(child->pid, &status, WNOHANG); }
#endif
    for (int i = 0; i < 2; i++) { free(child->pending[i].bytes); }
    free(child);
}
#endif

/* std.random seeds its generators from the operating system's random source. */
static uint64_t split_mix(uint64_t *value)
{
    uint64_t z = (*value += 0x9e3779b97f4a7c15ULL);
    z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ULL;
    z = (z ^ (z >> 27)) * 0x94d049bb133111ebULL;
    return z ^ (z >> 31);
}
uint64_t chi_random_entropy(void)
{
    uint64_t value = 0;
#ifdef _WIN32
    unsigned int low = 0, high = 0;
    if (rand_s(&low) == 0 && rand_s(&high) == 0) { return ((uint64_t)high << 32) | low; }
#elif defined(__wasi__)
    if (getentropy(&value, sizeof value) == 0) { return value; }
#else
    FILE *source = fopen("/dev/urandom", "rb");
    if (source)
    {
        size_t read_count = fread(&value, sizeof value, 1, source);
        (void)fclose(source);
        if (read_count == 1) { return value; }
    }
#endif
    value = (uint64_t)chi_time_monotonic() ^ ((uint64_t)chi_time_now() << 20) ^ (uint64_t)(uintptr_t)&value;
    return split_mix(&value);
}

/* std.env: the working directory and the operating system. */
chi_string *chi_env_current_directory(void)
{
#ifdef _WIN32
    DWORD size = GetCurrentDirectoryW(0, NULL);
    wchar_t *wide = malloc(((size_t)size + 1) * sizeof(wchar_t));
    if (!wide) { chi_trap("out of memory", 13); }
    DWORD length = GetCurrentDirectoryW(size + 1, wide);
    wide[length] = 0;
    char *utf8 = narrow_text(wide);
    free(wide);
    chi_string *result = chi_string_new(utf8, (int64_t)strlen(utf8));
    free(utf8);
    return result;
#else
    size_t capacity = 256;
    char *buffer = NULL;
    while (1)
    {
        char *grown = realloc(buffer, capacity);
        if (!grown) { free(buffer); chi_trap("out of memory", 13); }
        buffer = grown;
        if (getcwd(buffer, capacity)) { break; }
        if (errno != ERANGE) { buffer[0] = 0; break; }
        capacity *= 2;
    }
    chi_string *result = chi_string_new_lossy(buffer, (int64_t)strlen(buffer));
    free(buffer);
    return result;
#endif
}

chi_string *chi_env_os(void)
{
#ifdef _WIN32
    return chi_string_new("windows", 7);
#elif defined(__APPLE__)
    return chi_string_new("macos", 5);
#else
    return chi_string_new("linux", 5);
#endif
}

/* std.time: minutes east of UTC that local time is at an instant, from the operating system's
   time zone rules (so daylight saving time is right); 0 when it can't tell. */
static int64_t civil_days(int64_t year, int64_t month, int64_t day)
{
    year -= month <= 2;
    int64_t era = (year >= 0 ? year : year - 399) / 400;
    int64_t of_era = year - era * 400;
    int64_t of_year = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1;
    int64_t days = of_era * 365 + of_era / 4 - of_era / 100 + of_year;
    return era * 146097 + days - 719468;
}
int64_t chi_time_local_offset(int64_t milliseconds)
{
    time_t seconds = (time_t)(milliseconds >= 0 ? milliseconds / 1000 : (milliseconds - 999) / 1000);
    struct tm local, utc;
#ifdef _WIN32
    if (localtime_s(&local, &seconds) != 0 || gmtime_s(&utc, &seconds) != 0) { return 0; }
#else
    if (!localtime_r(&seconds, &local) || !gmtime_r(&seconds, &utc)) { return 0; }
#endif
    int64_t local_days = civil_days(local.tm_year + 1900, local.tm_mon + 1, local.tm_mday);
    int64_t utc_days = civil_days(utc.tm_year + 1900, utc.tm_mon + 1, utc.tm_mday);
    return (local_days - utc_days) * 1440 + (local.tm_hour - utc.tm_hour) * 60 + (local.tm_min - utc.tm_min);
}
