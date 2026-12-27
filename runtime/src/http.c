#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#include "chi_runtime.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* std.http (21.3). Windows uses WinHTTP; Linux and macOS load the system's libcurl when the first
   request is made, so neither building the runtime nor linking a program needs curl. The request
   runs while other tasks do; its body and headers are kept in this task's thread until the Chimera
   code takes them, because only the task holding the baton creates objects. */

enum { status_ok = 0, status_other = 4, status_invalid_url = 6, status_connect = 7, status_timeout = 8 };

typedef struct { char *bytes; size_t length, capacity; } http_buffer;
static void http_append(http_buffer *buffer, const char *bytes, size_t length)
{
    if (buffer->length + length + 1 > buffer->capacity)
    {
        size_t capacity = buffer->capacity ? buffer->capacity : 4096;
        while (capacity < buffer->length + length + 1) { capacity *= 2; }
        char *grown = realloc(buffer->bytes, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        buffer->bytes = grown;
        buffer->capacity = capacity;
    }
    memcpy(buffer->bytes + buffer->length, bytes, length);
    buffer->length += length;
}

#if defined(_MSC_VER) && !defined(__clang__)
static __declspec(thread) http_buffer received[2];
#else
static _Thread_local http_buffer received[2];
#endif

static char *copy_text(chi_string *text)
{
    if (memchr(text->bytes, 0, (size_t)text->byte_length)) { return NULL; }
    char *copy = malloc((size_t)text->byte_length + 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, text->bytes, (size_t)text->byte_length + 1);
    return copy;
}

static void forget(int index)
{
    free(received[index].bytes);
    received[index] = (http_buffer){ 0 };
}
/* Bodies are bytes; Chimera decides how to read them as text. */
chi_list *chi_http_body(void)
{
    chi_list *bytes = chi_bytes_new(received[0].bytes ? received[0].bytes : "", (int64_t)received[0].length);
    forget(0);
    return bytes;
}
chi_string *chi_http_headers(void)
{
    chi_string *text = chi_string_new_lossy(received[1].bytes ? received[1].bytes : "", (int64_t)received[1].length);
    forget(1);
    return text;
}

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#pragma comment(lib, "winhttp.lib")

static wchar_t *widen(const char *text)
{
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, NULL, 0);
    if (count <= 0) { return NULL; }
    wchar_t *wide = malloc((size_t)count * sizeof(wchar_t));
    if (!wide) { chi_trap("out of memory", 13); }
    (void)MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, wide, count);
    return wide;
}

static void report_windows(DWORD error)
{
    int status = error == ERROR_WINHTTP_TIMEOUT ? status_timeout :
        error == ERROR_WINHTTP_INVALID_URL || error == ERROR_WINHTTP_UNRECOGNIZED_SCHEME ? status_invalid_url :
        error == ERROR_WINHTTP_NAME_NOT_RESOLVED || error == ERROR_WINHTTP_CANNOT_CONNECT ? status_connect : status_other;
    /* Messages come in the system's language, so they're read as UTF-16 and stored as UTF-8. */
    wchar_t wide[256] = L"";
    char message[512] = "";
    if (FormatMessageW(FORMAT_MESSAGE_FROM_HMODULE | FORMAT_MESSAGE_IGNORE_INSERTS, GetModuleHandleW(L"winhttp.dll"), error, 0, wide, 256, NULL) ||
        FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, NULL, error, 0, wide, 256, NULL))
    { (void)WideCharToMultiByte(CP_UTF8, 0, wide, -1, message, sizeof message, NULL, NULL); }
    if (!message[0]) { (void)snprintf(message, sizeof message, "WinHTTP error %lu", (unsigned long)error); }
    size_t length = strlen(message);
    while (length > 0 && (message[length - 1] == '\n' || message[length - 1] == '\r' || message[length - 1] == ' ' || message[length - 1] == '.')) { message[--length] = 0; }
    chi_set_status(status, message);
}

/* WinHTTP's own time limits are for each step, and it only looks at them now and then. So its calls
   return at once here and say later, from a thread of theirs, how they went, while this thread
   waits no longer than the whole request may take, as libcurl does. */
typedef struct
{
    HANDLE stepped, closed;
    ULONGLONG deadline;
    DWORD error, length;
} http_progress;

static void CALLBACK on_progress(HINTERNET request, DWORD_PTR context, DWORD status, void *information, DWORD length)
{
    http_progress *progress = (http_progress *)context;
    (void)request;
    if (!progress) { return; }
    switch (status)
    {
        case WINHTTP_CALLBACK_STATUS_SENDREQUEST_COMPLETE:
        case WINHTTP_CALLBACK_STATUS_HEADERS_AVAILABLE:
            break;
        case WINHTTP_CALLBACK_STATUS_READ_COMPLETE:
            progress->length = length;
            break;
        case WINHTTP_CALLBACK_STATUS_REQUEST_ERROR:
            progress->error = ((WINHTTP_ASYNC_RESULT *)information)->dwError;
            break;
        case WINHTTP_CALLBACK_STATUS_HANDLE_CLOSING:
            (void)SetEvent(progress->closed);
            return;
        default:
            return;
    }
    (void)SetEvent(progress->stepped);
}

/* How the step that `started` tells about went: 0 or a WinHTTP error. */
static DWORD finish_step(http_progress *progress, BOOL started)
{
    if (!started) { return GetLastError(); }
    ULONGLONG now = GetTickCount64();
    DWORD left = now < progress->deadline ? (DWORD)(progress->deadline - now) : 0;
    return WaitForSingleObject(progress->stepped, left) == WAIT_OBJECT_0 ? progress->error : ERROR_WINHTTP_TIMEOUT;
}

int64_t chi_http_request(chi_string *method, chi_string *url, chi_list *body, chi_string *headers, int64_t timeout_ms)
{
    chi_set_status(status_ok, "");
    for (int i = 0; i < 2; i++) { free(received[i].bytes); received[i] = (http_buffer){ 0 }; }
    char *method_text = copy_text(method), *url_text = copy_text(url), *header_text = copy_text(headers);
    wchar_t *wide_method = method_text ? widen(method_text) : NULL, *wide_url = url_text ? widen(url_text) : NULL;
    wchar_t *wide_headers = header_text && header_text[0] ? widen(header_text) : NULL;
    free(method_text); free(url_text); free(header_text);
    int64_t status = -1;
    URL_COMPONENTS parts = { 0 };
    parts.dwStructSize = sizeof parts;
    parts.dwHostNameLength = parts.dwUrlPathLength = parts.dwExtraInfoLength = parts.dwSchemeLength = (DWORD)-1;
    if (!wide_method || !wide_url || !WinHttpCrackUrl(wide_url, 0, 0, &parts) || parts.dwHostNameLength == 0)
    {
        chi_set_status(status_invalid_url, "the URL isn't a valid http or https address");
        free(wide_method); free(wide_url); free(wide_headers);
        return status;
    }
    wchar_t *host = malloc(((size_t)parts.dwHostNameLength + 1) * sizeof(wchar_t));
    if (!host) { chi_trap("out of memory", 13); }
    memcpy(host, parts.lpszHostName, parts.dwHostNameLength * sizeof(wchar_t));
    host[parts.dwHostNameLength] = 0;
    const wchar_t *path = parts.dwUrlPathLength + parts.dwExtraInfoLength > 0 ? parts.lpszUrlPath : L"/";
    chi_blocking_begin();
    int timeout = timeout_ms > 0 && timeout_ms < 0x7fffffff ? (int)timeout_ms : 30000;
    http_progress progress = { 0 };
    char chunk[16384];
    progress.deadline = GetTickCount64() + (ULONGLONG)timeout;
    progress.stepped = CreateEventW(NULL, FALSE, FALSE, NULL);
    progress.closed = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!progress.stepped || !progress.closed) { chi_trap("out of memory", 13); }
    HINTERNET session = WinHttpOpen(L"Chimera", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, WINHTTP_FLAG_ASYNC);
    HINTERNET connection = NULL, request = NULL;
    DWORD failure = 0;
    if (!session) { failure = GetLastError(); }
    else
    {
        (void)WinHttpSetTimeouts(session, timeout, timeout, timeout, timeout);
        connection = WinHttpConnect(session, host, parts.nPort, 0);
        if (!connection) { failure = GetLastError(); }
    }
    if (connection)
    {
        request = WinHttpOpenRequest(connection, wide_method, path, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
            parts.nScheme == INTERNET_SCHEME_HTTPS ? WINHTTP_FLAG_SECURE : 0);
        if (!request) { failure = GetLastError(); }
    }
    if (request)
    {
        DWORD_PTR context = (DWORD_PTR)&progress;
        if (!WinHttpSetOption(request, WINHTTP_OPTION_CONTEXT_VALUE, &context, sizeof context) ||
            WinHttpSetStatusCallback(request, on_progress, WINHTTP_CALLBACK_FLAG_ALL_COMPLETIONS | WINHTTP_CALLBACK_FLAG_HANDLES, 0) == WINHTTP_INVALID_STATUS_CALLBACK)
        {
            failure = GetLastError();
            (void)SetEvent(progress.closed);
        }
    }
    if (request && !failure)
    {
        DWORD decompression = WINHTTP_DECOMPRESSION_FLAG_ALL;
        (void)WinHttpSetOption(request, WINHTTP_OPTION_DECOMPRESSION, &decompression, sizeof decompression);
        DWORD length = (DWORD)chi_list_length(body);
        failure = finish_step(&progress, WinHttpSendRequest(request, wide_headers ? wide_headers : WINHTTP_NO_ADDITIONAL_HEADERS, wide_headers ? (DWORD)-1L : 0,
            length ? chi_list_data(body) : WINHTTP_NO_REQUEST_DATA, length, length, (DWORD_PTR)&progress));
        if (!failure) { failure = finish_step(&progress, WinHttpReceiveResponse(request, NULL)); }
        if (!failure)
        {
            DWORD code = 0, size = sizeof code;
            if (WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &code, &size, WINHTTP_NO_HEADER_INDEX))
            { status = (int64_t)code; }
            size = 0;
            (void)WinHttpQueryHeaders(request, WINHTTP_QUERY_RAW_HEADERS_CRLF, WINHTTP_HEADER_NAME_BY_INDEX, WINHTTP_NO_OUTPUT_BUFFER, &size, WINHTTP_NO_HEADER_INDEX);
            if (size > 0)
            {
                wchar_t *raw = malloc(size + sizeof(wchar_t));
                if (!raw) { chi_trap("out of memory", 13); }
                if (WinHttpQueryHeaders(request, WINHTTP_QUERY_RAW_HEADERS_CRLF, WINHTTP_HEADER_NAME_BY_INDEX, raw, &size, WINHTTP_NO_HEADER_INDEX))
                {
                    int bytes = WideCharToMultiByte(CP_UTF8, 0, raw, (int)(size / sizeof(wchar_t)), NULL, 0, NULL, NULL);
                    char *text = malloc((size_t)bytes + 1);
                    if (!text) { chi_trap("out of memory", 13); }
                    (void)WideCharToMultiByte(CP_UTF8, 0, raw, (int)(size / sizeof(wchar_t)), text, bytes, NULL, NULL);
                    http_append(&received[1], text, (size_t)bytes);
                    free(text);
                }
                free(raw);
            }
            while (!(failure = finish_step(&progress, WinHttpReadData(request, chunk, sizeof chunk, NULL))) && progress.length > 0)
            { http_append(&received[0], chunk, progress.length); }
            /* WinHTTP takes a body that ends too soon as a whole one. It leaves out the length of those it decompresses. */
            ULONGLONG expected = 0;
            size = sizeof expected;
            if (!failure && code != 204 && code != 304 && wcscmp(wide_method, L"HEAD") != 0 &&
                WinHttpQueryHeaders(request, WINHTTP_QUERY_CONTENT_LENGTH | WINHTTP_QUERY_FLAG_NUMBER64, WINHTTP_HEADER_NAME_BY_INDEX, &expected, &size, WINHTTP_NO_HEADER_INDEX) &&
                received[0].length < expected)
            { failure = ERROR_WINHTTP_CONNECTION_ERROR; }
        }
    }
    if (request)
    {
        /* A step may still be under way, with `chunk` or the body. It's over once the handle is. */
        (void)WinHttpCloseHandle(request);
        (void)WaitForSingleObject(progress.closed, INFINITE);
    }
    if (connection) { WinHttpCloseHandle(connection); }
    if (session) { WinHttpCloseHandle(session); }
    (void)CloseHandle(progress.stepped);
    (void)CloseHandle(progress.closed);
    chi_blocking_end();
    if (failure) { report_windows(failure); status = -1; }
    free(host); free(wide_method); free(wide_url); free(wide_headers);
    return status;
}

#else
#include <dlfcn.h>

/* The parts of libcurl's stable C interface that requests use. */
typedef void curl_handle;
typedef struct curl_list curl_list;
typedef int curl_code;
enum
{
    option_write_data = 10001, option_url = 10002, option_post_fields = 10015, option_user_agent = 10018, option_http_header = 10023,
    option_header_data = 10029, option_custom_request = 10036, option_no_body = 44, option_follow_location = 52, option_no_signal = 99,
    option_accept_encoding = 10102, option_timeout_ms = 155, option_connect_timeout_ms = 156, option_write_function = 20011,
    option_header_function = 20079, option_post_field_size = 30120, info_response_code = 0x200002
};
enum { curl_ok = 0, curl_unsupported_protocol = 1, curl_bad_url = 3, curl_no_proxy = 5, curl_no_host = 6, curl_no_connection = 7, curl_timed_out = 28 };

static struct
{
    int loaded;
    curl_code (*global_init)(long flags);
    curl_handle *(*easy_init)(void);
    curl_code (*easy_setopt)(curl_handle *handle, int option, ...);
    curl_code (*easy_perform)(curl_handle *handle);
    curl_code (*easy_getinfo)(curl_handle *handle, int info, ...);
    void (*easy_cleanup)(curl_handle *handle);
    const char *(*easy_strerror)(curl_code code);
    curl_list *(*slist_append)(curl_list *list, const char *text);
    void (*slist_free_all)(curl_list *list);
} curl;

/* Called with the baton held, so it runs once. */
static int load_curl(void)
{
#ifdef __wasi__
    /* WASI 0.1 has no sockets. */
    return 0;
#endif
    if (curl.loaded) { return curl.loaded > 0; }
#ifdef __APPLE__
    const char *names[] = { "libcurl.4.dylib", "/usr/lib/libcurl.4.dylib", "libcurl.dylib" };
#else
    const char *names[] = { "libcurl.so.4", "libcurl-gnutls.so.4", "libcurl.so" };
#endif
    void *library = NULL;
    for (size_t i = 0; i < sizeof names / sizeof names[0] && !library; i++) { library = dlopen(names[i], RTLD_NOW | RTLD_LOCAL); }
    curl.loaded = -1;
    if (!library) { return 0; }
#define CHI_CURL(field, symbol) if (!(*(void **)&curl.field = dlsym(library, symbol))) { return 0; }
    CHI_CURL(global_init, "curl_global_init")
    CHI_CURL(easy_init, "curl_easy_init")
    CHI_CURL(easy_setopt, "curl_easy_setopt")
    CHI_CURL(easy_perform, "curl_easy_perform")
    CHI_CURL(easy_getinfo, "curl_easy_getinfo")
    CHI_CURL(easy_cleanup, "curl_easy_cleanup")
    CHI_CURL(easy_strerror, "curl_easy_strerror")
    CHI_CURL(slist_append, "curl_slist_append")
    CHI_CURL(slist_free_all, "curl_slist_free_all")
#undef CHI_CURL
    if (curl.global_init(3) != curl_ok) { return 0; }
    curl.loaded = 1;
    return 1;
}

static size_t collect(char *data, size_t size, size_t count, void *target)
{
    http_append(target, data, size * count);
    return size * count;
}

/* Only the final response's headers count, after any redirects. */
static size_t collect_header(char *data, size_t size, size_t count, void *target)
{
    http_buffer *buffer = target;
    if (size * count >= 5 && memcmp(data, "HTTP/", 5) == 0) { buffer->length = 0; }
    http_append(buffer, data, size * count);
    return size * count;
}

int64_t chi_http_request(chi_string *method, chi_string *url, chi_list *body, chi_string *headers, int64_t timeout_ms)
{
    chi_set_status(status_ok, "");
    for (int i = 0; i < 2; i++) { free(received[i].bytes); received[i] = (http_buffer){ 0 }; }
#ifdef __wasi__
    if (!load_curl()) { chi_set_status(status_other, "HTTP requests aren't available in WebAssembly"); return -1; }
#else
    if (!load_curl()) { chi_set_status(status_other, "HTTP requests need libcurl, which wasn't found on this system"); return -1; }
#endif
    char *method_text = copy_text(method), *url_text = copy_text(url), *header_text = copy_text(headers);
    if (!method_text || !url_text || !header_text)
    {
        chi_set_status(status_invalid_url, "the URL, method and headers can't contain NUL characters");
        free(method_text); free(url_text); free(header_text);
        return -1;
    }
    curl_list *list = NULL;
    for (char *line = strtok(header_text, "\r\n"); line; line = strtok(NULL, "\r\n")) { list = curl.slist_append(list, line); }
    curl_handle *handle = curl.easy_init();
    int64_t status = -1;
    if (!handle) { chi_set_status(status_other, "libcurl couldn't start a request"); }
    else
    {
        long timeout = timeout_ms > 0 ? (long)timeout_ms : 30000L;
        (void)curl.easy_setopt(handle, option_url, url_text);
        (void)curl.easy_setopt(handle, option_custom_request, method_text);
        if (strcmp(method_text, "HEAD") == 0) { (void)curl.easy_setopt(handle, option_no_body, 1L); }
        if (chi_list_length(body) > 0 || strcmp(method_text, "POST") == 0 || strcmp(method_text, "PUT") == 0 || strcmp(method_text, "PATCH") == 0)
        {
            (void)curl.easy_setopt(handle, option_post_fields, chi_list_length(body) > 0 ? (const char *)chi_list_data(body) : "");
            (void)curl.easy_setopt(handle, option_post_field_size, (int64_t)chi_list_length(body));
        }
        if (list) { (void)curl.easy_setopt(handle, option_http_header, list); }
        (void)curl.easy_setopt(handle, option_user_agent, "Chimera");
        (void)curl.easy_setopt(handle, option_follow_location, 1L);
        (void)curl.easy_setopt(handle, option_no_signal, 1L);
        (void)curl.easy_setopt(handle, option_accept_encoding, "");
        (void)curl.easy_setopt(handle, option_timeout_ms, timeout);
        (void)curl.easy_setopt(handle, option_connect_timeout_ms, timeout);
        (void)curl.easy_setopt(handle, option_write_function, collect);
        (void)curl.easy_setopt(handle, option_write_data, &received[0]);
        (void)curl.easy_setopt(handle, option_header_function, collect_header);
        (void)curl.easy_setopt(handle, option_header_data, &received[1]);
        chi_blocking_begin();
        curl_code result = curl.easy_perform(handle);
        chi_blocking_end();
        if (result == curl_ok)
        {
            long code = 0;
            (void)curl.easy_getinfo(handle, info_response_code, &code);
            status = code;
        }
        else
        {
            int kind = result == curl_timed_out ? status_timeout : result == curl_bad_url || result == curl_unsupported_protocol ? status_invalid_url :
                result == curl_no_host || result == curl_no_connection || result == curl_no_proxy ? status_connect : status_other;
            chi_set_status(kind, curl.easy_strerror(result));
        }
        curl.easy_cleanup(handle);
    }
    if (list) { curl.slist_free_all(list); }
    free(method_text); free(url_text); free(header_text);
    return status;
}
#endif
