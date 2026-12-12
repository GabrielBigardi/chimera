#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#if defined(__APPLE__) && !defined(_DARWIN_C_SOURCE)
/* netinet/tcp.h uses BSD types that strict POSIX mode hides on macOS. */
#define _DARWIN_C_SOURCE
#endif
#include "chi_runtime.h"

#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* std.net (21.3): TCP connections and listeners. Connecting, accepting, reading and writing block
   only their own task's thread, so other tasks keep running. Bytes are kept in malloc'd buffers
   while a call waits, because only the task holding the baton creates objects. */

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#pragma comment(lib, "ws2_32.lib")
typedef SOCKET net_fd;
#define NET_INVALID INVALID_SOCKET
#define net_error() WSAGetLastError()
#define net_close_fd closesocket
#define NET_IN_PROGRESS WSAEWOULDBLOCK
#define NET_TIMED_OUT WSAETIMEDOUT
#define NET_WOULD_BLOCK WSAEWOULDBLOCK
#define NET_REFUSED WSAECONNREFUSED
#define NET_RESET WSAECONNRESET
#define NET_ABORTED WSAECONNABORTED
#define NET_IN_USE WSAEADDRINUSE
#define NET_UNREACHABLE WSAEHOSTUNREACH
#define NET_NETWORK_UNREACHABLE WSAENETUNREACH
#define NET_DENIED WSAEACCES
#define NET_NOT_AVAILABLE WSAEADDRNOTAVAIL
#else
#include <fcntl.h>
#include <netdb.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <arpa/inet.h>
#include <poll.h>
#include <signal.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>
typedef int net_fd;
#define NET_INVALID (-1)
#define net_error() errno
#define net_close_fd close
#define NET_IN_PROGRESS EINPROGRESS
#define NET_TIMED_OUT ETIMEDOUT
#define NET_WOULD_BLOCK EWOULDBLOCK
#define NET_REFUSED ECONNREFUSED
#define NET_RESET ECONNRESET
#define NET_ABORTED ECONNABORTED
#define NET_IN_USE EADDRINUSE
#define NET_UNREACHABLE EHOSTUNREACH
#define NET_NETWORK_UNREACHABLE ENETUNREACH
#define NET_DENIED EACCES
#define NET_NOT_AVAILABLE EADDRNOTAVAIL
#endif

enum { status_ok = 0, status_exists = 3, status_other = 4, status_end = 5, status_address = 6, status_connect = 7, status_timeout = 8, status_closed = 9 };

/* A socket and the bytes read past the last line `readLine` returned. Sockets don't block: each
   wait polls in short slices, so `close` from another task ends a wait on any system. While a
   call waits (`busy`), `close` only marks the socket, and the waiting call closes it. */
typedef struct
{
    net_fd fd;
    volatile int closed;
    int busy;
    int64_t timeout_ms;
    char *pending;
    size_t length, capacity;
    char peer[64];
} net_socket;

static void net_start(void)
{
#ifdef _WIN32
    static INIT_ONCE once = INIT_ONCE_STATIC_INIT;
    BOOL pending = FALSE;
    if (InitOnceBeginInitialize(&once, 0, &pending, NULL) && pending)
    {
        WSADATA data;
        WSAStartup(MAKEWORD(2, 2), &data);
        InitOnceComplete(&once, 0, NULL);
    }
#else
#if !defined(MSG_NOSIGNAL)
    /* Writing to a connection the other side closed is an error to report, not a reason to quit.
       Linux says so per call with MSG_NOSIGNAL; macOS needs SIGPIPE ignored. */
    static volatile int started;
    if (!started) { signal(SIGPIPE, SIG_IGN); started = 1; }
#endif
#endif
}

static const char *describe(int error)
{
    switch (error)
    {
        case NET_REFUSED: return "the connection was refused";
        case NET_RESET: return "the connection was reset";
        case NET_ABORTED: return "the connection was aborted";
        case NET_TIMED_OUT: return "the connection timed out";
        case NET_IN_USE: return "the address is already in use";
        case NET_UNREACHABLE: return "the host is unreachable";
        case NET_NETWORK_UNREACHABLE: return "the network is unreachable";
        case NET_DENIED: return "permission denied";
        case NET_NOT_AVAILABLE: return "the address isn't available on this computer";
        default: return NULL;
    }
}

static void fail(int64_t status, int error)
{
    char message[96];
    const char *text = describe(error);
    if (text) { chi_set_status(status, text); return; }
    snprintf(message, sizeof message, "socket error %d", error);
    chi_set_status(status, message);
}

/* A call that would have to wait; Linux gives EAGAIN and EWOULDBLOCK the same number. */
#if defined(_WIN32) || EAGAIN == EWOULDBLOCK
static int would_block(int error) { return error == NET_WOULD_BLOCK; }
#else
static int would_block(int error) { return error == NET_WOULD_BLOCK || error == EAGAIN; }
#endif
static int is_timeout(int error) { return error == NET_TIMED_OUT || would_block(error); }

static void set_blocking(net_fd fd, int blocking)
{
#ifdef _WIN32
    u_long mode = blocking ? 0 : 1;
    ioctlsocket(fd, FIONBIO, &mode);
#else
    int flags = fcntl(fd, F_GETFL, 0);
    fcntl(fd, F_SETFL, blocking ? flags & ~O_NONBLOCK : flags | O_NONBLOCK);
#endif
}

enum { wait_ready = 1, wait_timeout = 0, wait_error = -1, wait_closed = -2 };

/* Waits until the socket can be read (or written), giving up at `deadline` (in nanoseconds from
   chi_time_monotonic; 0 never gives up) or once the socket is closed. */
static int wait_for(net_socket *socket_, short events, int64_t deadline)
{
    for (;;)
    {
        if (socket_->closed) { return wait_closed; }
        int slice = 250;
        if (deadline)
        {
            int64_t left = (deadline - chi_time_monotonic()) / 1000000;
            if (left <= 0) { return wait_timeout; }
            if (left < slice) { slice = (int)left; }
        }
        struct pollfd wanted = { 0 };
        wanted.fd = socket_->fd;
        wanted.events = events;
#ifdef _WIN32
        int ready = WSAPoll(&wanted, 1, slice);
#else
        int ready = poll(&wanted, 1, slice);
        if (ready < 0 && errno == EINTR) { continue; }
#endif
        if (ready < 0) { return wait_error; }
        if (ready > 0) { return wait_ready; }
    }
}

static int64_t deadline_of(net_socket *socket_) { return socket_->timeout_ms > 0 ? chi_time_monotonic() + socket_->timeout_ms * 1000000 : 0; }

/* A call that waits marks the socket busy while it does, and closes it afterwards if `close` was
   called meanwhile. Both run while holding the baton. */
static void begin_wait(net_socket *socket_) { socket_->busy++; chi_blocking_begin(); }
static void end_wait(net_socket *socket_)
{
    chi_blocking_end();
    if (--socket_->busy == 0 && socket_->closed && socket_->fd != NET_INVALID)
    {
        net_close_fd(socket_->fd);
        socket_->fd = NET_INVALID;
    }
}

static int closed_status(net_socket *socket_)
{
    if (socket_->closed || socket_->fd == NET_INVALID) { chi_set_status(status_closed, "it's closed"); return 1; }
    return 0;
}

/* Waits for a connection under way: 1 once it's done (well or not), 0 on timing out, -1 on
   errors. Windows uses select, since WSAPoll on older versions misses failed connections. */
static int wait_connected(net_fd fd, int64_t timeout_ms)
{
#ifdef _WIN32
    fd_set writable, failed;
    FD_ZERO(&writable);
    FD_ZERO(&failed);
    FD_SET(fd, &writable);
    FD_SET(fd, &failed);
    struct timeval limit = { (long)(timeout_ms / 1000), (long)(timeout_ms % 1000 * 1000) };
    int ready = select(0, NULL, &writable, &failed, timeout_ms > 0 ? &limit : NULL);
    return ready == SOCKET_ERROR ? -1 : ready > 0;
#else
    struct pollfd wanted = { 0 };
    wanted.fd = fd;
    wanted.events = POLLOUT;
    int ready = poll(&wanted, 1, timeout_ms > 0 ? (int)timeout_ms : -1);
    return ready < 0 ? -1 : ready > 0;
#endif
}

static void describe_address(const struct sockaddr *address, char *text, size_t size)
{
    char host[INET6_ADDRSTRLEN] = "?";
    int port = 0;
    if (address->sa_family == AF_INET)
    {
        const struct sockaddr_in *ipv4 = (const struct sockaddr_in *)address;
        inet_ntop(AF_INET, (void *)&ipv4->sin_addr, host, sizeof host);
        port = ntohs(ipv4->sin_port);
        snprintf(text, size, "%s:%d", host, port);
    }
    else if (address->sa_family == AF_INET6)
    {
        const struct sockaddr_in6 *ipv6 = (const struct sockaddr_in6 *)address;
        inet_ntop(AF_INET6, (void *)&ipv6->sin6_addr, host, sizeof host);
        port = ntohs(ipv6->sin6_port);
        snprintf(text, size, "[%s]:%d", host, port);
    }
    else { snprintf(text, size, "?"); }
}

static int64_t wrap(net_fd fd, const struct sockaddr *peer)
{
    net_socket *socket_ = calloc(1, sizeof *socket_);
    if (!socket_) { chi_trap("out of memory", 13); }
    socket_->fd = fd;
    if (peer) { describe_address(peer, socket_->peer, sizeof socket_->peer); }
    return (int64_t)(intptr_t)socket_;
}

static char *host_text(chi_string *host)
{
    if (memchr(host->bytes, 0, (size_t)host->byte_length)) { return NULL; }
    char *copy = malloc((size_t)host->byte_length + 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, host->bytes, (size_t)host->byte_length + 1);
    return copy;
}

static struct addrinfo *resolve(chi_string *host, int64_t port, int passive)
{
    if (port < 0 || port > 65535) { chi_set_status(status_address, "the port must be from 0 to 65535"); return NULL; }
    char *name = host_text(host);
    if (!name) { chi_set_status(status_address, "the host name has a NUL character"); return NULL; }
    char service[8];
    snprintf(service, sizeof service, "%d", (int)port);
    struct addrinfo hints = { 0 }, *addresses = NULL;
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    hints.ai_flags = passive ? AI_PASSIVE : 0;
    chi_blocking_begin();
    int failed = getaddrinfo(name[0] ? name : NULL, service, &hints, &addresses);
    chi_blocking_end();
    if (failed || !addresses)
    {
        char message[160];
        snprintf(message, sizeof message, "couldn't find the address of `%.100s`", name);
        chi_set_status(status_address, message);
        free(name);
        return NULL;
    }
    free(name);
    return addresses;
}

/* Connects to the first address of `host` that answers within `timeout_ms` (0 waits as long as
   the system does); returns a handle, or 0 with the status set. */
int64_t chi_net_connect(chi_string *host, int64_t port, int64_t timeout_ms)
{
    net_start();
    chi_set_status(status_ok, "");
    struct addrinfo *addresses = resolve(host, port, 0);
    if (!addresses) { return 0; }
    net_fd connected = NET_INVALID;
    int error = 0, timed_out = 0;
    struct sockaddr_storage peer;
    chi_blocking_begin();
    for (struct addrinfo *address = addresses; address && connected == NET_INVALID; address = address->ai_next)
    {
        net_fd fd = socket(address->ai_family, address->ai_socktype, address->ai_protocol);
        if (fd == NET_INVALID) { error = net_error(); continue; }
        set_blocking(fd, 0);
        if (connect(fd, address->ai_addr, (int)address->ai_addrlen) != 0)
        {
            error = net_error();
            if (error != NET_IN_PROGRESS && !would_block(error)) { net_close_fd(fd); continue; }
            int ready = wait_connected(fd, timeout_ms);
            if (ready <= 0) { error = ready == 0 ? NET_TIMED_OUT : net_error(); timed_out = ready == 0; net_close_fd(fd); continue; }
            int result = 0;
            socklen_t size = sizeof result;
            getsockopt(fd, SOL_SOCKET, SO_ERROR, (char *)&result, &size);
            if (result != 0) { error = result; net_close_fd(fd); continue; }
        }
        int on = 1;
        setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, (const char *)&on, sizeof on);
        memcpy(&peer, address->ai_addr, address->ai_addrlen);
        connected = fd;
    }
    chi_blocking_end();
    freeaddrinfo(addresses);
    if (connected == NET_INVALID)
    {
        fail(timed_out || error == NET_TIMED_OUT ? status_timeout : status_connect, error);
        return 0;
    }
    return wrap(connected, (struct sockaddr *)&peer);
}

/* Listens on `host` (empty for every address) and `port` (0 lets the system pick one). */
int64_t chi_net_listen(chi_string *host, int64_t port)
{
    net_start();
    chi_set_status(status_ok, "");
    struct addrinfo *addresses = resolve(host, port, 1);
    if (!addresses) { return 0; }
    net_fd listening = NET_INVALID;
    int error = 0;
    for (struct addrinfo *address = addresses; address && listening == NET_INVALID; address = address->ai_next)
    {
        net_fd fd = socket(address->ai_family, address->ai_socktype, address->ai_protocol);
        if (fd == NET_INVALID) { error = net_error(); continue; }
#ifndef _WIN32
        /* Lets a restarted server take its port back while old connections wind down. Windows
           would let another program share the port instead, so it isn't set there. */
        int on = 1;
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &on, sizeof on);
#endif
        /* `::` takes IPv4 connections too, as it does on Linux, so an empty host means every address. */
        int off = 0;
        if (address->ai_family == AF_INET6) { setsockopt(fd, IPPROTO_IPV6, IPV6_V6ONLY, (const char *)&off, sizeof off); }
        if (bind(fd, address->ai_addr, (int)address->ai_addrlen) != 0 || listen(fd, SOMAXCONN) != 0)
        {
            error = net_error();
            net_close_fd(fd);
            continue;
        }
        set_blocking(fd, 0);
        listening = fd;
    }
    freeaddrinfo(addresses);
    if (listening == NET_INVALID)
    {
        fail(error == NET_IN_USE ? status_exists : status_other, error);
        return 0;
    }
    return wrap(listening, NULL);
}

int64_t chi_net_local_port(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    struct sockaddr_storage address;
    socklen_t size = sizeof address;
    if (getsockname(socket_->fd, (struct sockaddr *)&address, &size) != 0) { return 0; }
    if (address.ss_family == AF_INET) { return ntohs(((struct sockaddr_in *)&address)->sin_port); }
    if (address.ss_family == AF_INET6) { return ntohs(((struct sockaddr_in6 *)&address)->sin6_port); }
    return 0;
}

/* Waits for the next connection to a listener. */
int64_t chi_net_accept(int64_t handle)
{
    net_socket *listener = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(listener)) { return 0; }
    struct sockaddr_storage peer;
    socklen_t size = sizeof peer;
    net_fd fd = NET_INVALID;
    int error = 0, waited = wait_ready;
    begin_wait(listener);
    for (;;)
    {
        waited = wait_for(listener, POLLIN, 0);
        if (waited != wait_ready) { error = waited == wait_error ? net_error() : 0; break; }
        size = sizeof peer;
        fd = accept(listener->fd, (struct sockaddr *)&peer, &size);
        if (fd != NET_INVALID) { break; }
        error = net_error();
        /* Another task took the connection, or it went away before it was accepted. */
        if (would_block(error) || error == NET_ABORTED) { continue; }
        break;
    }
    end_wait(listener);
    if (fd == NET_INVALID)
    {
        if (waited == wait_closed) { chi_set_status(status_closed, "it's closed"); }
        else { fail(status_other, error); }
        return 0;
    }
    set_blocking(fd, 0);
    int on = 1;
    setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, (const char *)&on, sizeof on);
    return wrap(fd, (struct sockaddr *)&peer);
}

chi_string *chi_net_peer(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    return chi_string_new(socket_->peer, (int64_t)strlen(socket_->peer));
}

/* Gives up on reads and writes that wait longer than `timeout_ms`; 0 waits forever. */
void chi_net_set_timeout(int64_t handle, int64_t timeout_ms)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    socket_->timeout_ms = timeout_ms < 0 ? 0 : timeout_ms;
}

static void wait_failed(int waited, int error)
{
    if (waited == wait_timeout) { chi_set_status(status_timeout, "it timed out"); }
    else if (waited == wait_closed) { chi_set_status(status_closed, "it's closed"); }
    else { fail(is_timeout(error) ? status_timeout : status_other, error); }
}

/* Receives more bytes into the pending buffer; 1 when some came, 0 at the end, -1 on errors. */
static int receive_more(net_socket *socket_, size_t wanted)
{
    if (socket_->length + wanted > socket_->capacity)
    {
        size_t capacity = socket_->capacity ? socket_->capacity : 4096;
        while (capacity < socket_->length + wanted) { capacity *= 2; }
        char *grown = realloc(socket_->pending, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        socket_->pending = grown;
        socket_->capacity = capacity;
    }
    int64_t deadline = deadline_of(socket_);
    int count = -1, error = 0, waited = wait_ready;
    begin_wait(socket_);
    for (;;)
    {
        count = (int)recv(socket_->fd, socket_->pending + socket_->length, (int)wanted, 0);
        if (count >= 0) { break; }
        error = net_error();
        if (!would_block(error)) { break; }
        waited = wait_for(socket_, POLLIN, deadline);
        if (waited != wait_ready) { break; }
    }
    end_wait(socket_);
    if (count < 0)
    {
        wait_failed(waited, error);
        return -1;
    }
    socket_->length += (size_t)count;
    return count > 0;
}

static void consume(net_socket *socket_, size_t count)
{
    memmove(socket_->pending, socket_->pending + count, socket_->length - count);
    socket_->length -= count;
}

/* Up to `limit` bytes, waiting until some arrive; empty with status 5 once the other side has
   finished sending. */
chi_list *chi_net_read(int64_t handle, int64_t limit)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(socket_)) { return chi_bytes_new("", 0); }
    if (limit <= 0) { limit = 65536; }
    if (limit > 1 << 24) { limit = 1 << 24; }
    if (socket_->length == 0)
    {
        int received = receive_more(socket_, (size_t)limit);
        if (received < 0) { return chi_bytes_new("", 0); }
        if (received == 0) { chi_set_status(status_end, ""); return chi_bytes_new("", 0); }
    }
    size_t count = socket_->length < (size_t)limit ? socket_->length : (size_t)limit;
    chi_list *bytes = chi_bytes_new(socket_->pending, (int64_t)count);
    consume(socket_, count);
    return bytes;
}

/* The next line without its line break; status 5 at the end, and the last line may have no
   line break. */
chi_string *chi_net_read_line(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(socket_)) { return chi_string_new("", 0); }
    size_t searched = 0;
    for (;;)
    {
        char *end = socket_->length > searched ? memchr(socket_->pending + searched, '\n', socket_->length - searched) : NULL;
        size_t count = end ? (size_t)(end - socket_->pending) : socket_->length;
        if (end || searched == SIZE_MAX)
        {
            size_t line = count > 0 && socket_->pending[count - 1] == '\r' ? count - 1 : count;
            if (!chi_utf8_valid(socket_->pending, (int64_t)line))
            {
                consume(socket_, end ? count + 1 : count);
                chi_set_status(status_other, "the line isn't UTF-8 text; read it with read");
                return chi_string_new("", 0);
            }
            chi_string *text = chi_string_new(socket_->pending, (int64_t)line);
            consume(socket_, end ? count + 1 : count);
            return text;
        }
        searched = socket_->length;
        int received = receive_more(socket_, 4096);
        if (received < 0) { return chi_string_new("", 0); }
        if (received == 0)
        {
            if (socket_->length == 0) { chi_set_status(status_end, ""); return chi_string_new("", 0); }
            searched = SIZE_MAX;
        }
    }
}

/* Sends every byte. */
int64_t chi_net_write(int64_t handle, chi_list *bytes)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(socket_)) { return 0; }
    size_t length = (size_t)chi_list_length(bytes);
    char *copy = malloc(length ? length : 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, chi_list_data(bytes), length);
    size_t sent = 0;
    int error = 0, waited = wait_ready;
    int64_t deadline = deadline_of(socket_);
    begin_wait(socket_);
    while (sent < length)
    {
        size_t chunk = length - sent > 1 << 30 ? 1 << 30 : length - sent;
#if defined(MSG_NOSIGNAL)
        int count = (int)send(socket_->fd, copy + sent, (int)chunk, MSG_NOSIGNAL);
#else
        int count = (int)send(socket_->fd, copy + sent, (int)chunk, 0);
#endif
        if (count >= 0) { sent += (size_t)count; continue; }
        error = net_error();
        if (!would_block(error)) { waited = wait_error; break; }
        waited = wait_for(socket_, POLLOUT, deadline);
        if (waited != wait_ready) { break; }
    }
    end_wait(socket_);
    free(copy);
    if (sent < length) { wait_failed(waited, error); return 0; }
    return 1;
}

/* Tells the other side nothing more is coming, while still reading what it sends. */
void chi_net_finish(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    if (socket_->fd == NET_INVALID || socket_->closed) { return; }
#ifdef _WIN32
    shutdown(socket_->fd, SD_SEND);
#else
    shutdown(socket_->fd, SHUT_WR);
#endif
}

/* Closes the socket now, or when the call waiting on it notices, within a quarter second. */
void chi_net_close(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    if (socket_->closed) { return; }
    socket_->closed = 1;
    if (socket_->busy == 0 && socket_->fd != NET_INVALID)
    {
        net_close_fd(socket_->fd);
        socket_->fd = NET_INVALID;
    }
}

/* Runs when the last reference to the socket goes away; nothing can be waiting on it then. */
void chi_net_free(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    if (!socket_) { return; }
    if (socket_->fd != NET_INVALID) { net_close_fd(socket_->fd); }
    free(socket_->pending);
    free(socket_);
}
