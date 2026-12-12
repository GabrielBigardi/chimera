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
#define SECURITY_WIN32
#include <security.h>
/* For SCH_CREDENTIALS, which the SDK declares only with this name defined. */
#define SCHANNEL_USE_BLACKLISTS
#include <subauth.h>
#include <schannel.h>
#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "secur32.lib")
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
#include <dlfcn.h>
#include <poll.h>
#include <pthread.h>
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

enum { status_ok = 0, status_exists = 3, status_other = 4, status_end = 5, status_address = 6, status_connect = 7, status_timeout = 8, status_closed = 9, status_tls = 10 };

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
    /* The other side, or for UDP the sender of the last datagram received. */
    char peer[64];
    char peer_host[INET6_ADDRSTRLEN];
    int peer_port;
    int family;
    /* A TLS session over the socket (tls_state), or NULL. */
    void *tls;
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

enum { wait_ready = 1, wait_timeout = 0, wait_error = -1, wait_closed = -2, wait_tls = -3 };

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

/* Records an address as the socket's peer: its host, its port, and both as `host:port`. An IPv4
   address that a dual-stack socket saw as `::ffff:a.b.c.d` is shown as `a.b.c.d`. */
static void describe_address(const struct sockaddr *address, net_socket *socket_)
{
    char *host = socket_->peer_host;
    snprintf(host, sizeof socket_->peer_host, "?");
    socket_->peer_port = 0;
    if (address->sa_family == AF_INET)
    {
        const struct sockaddr_in *ipv4 = (const struct sockaddr_in *)address;
        inet_ntop(AF_INET, (void *)&ipv4->sin_addr, host, sizeof socket_->peer_host);
        socket_->peer_port = ntohs(ipv4->sin_port);
        snprintf(socket_->peer, sizeof socket_->peer, "%s:%d", host, socket_->peer_port);
    }
    else if (address->sa_family == AF_INET6)
    {
        const struct sockaddr_in6 *ipv6 = (const struct sockaddr_in6 *)address;
        const unsigned char *bytes = (const unsigned char *)&ipv6->sin6_addr;
        static const unsigned char mapped[12] = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff };
        socket_->peer_port = ntohs(ipv6->sin6_port);
        if (memcmp(bytes, mapped, sizeof mapped) == 0)
        {
            inet_ntop(AF_INET, (void *)(bytes + 12), host, sizeof socket_->peer_host);
            snprintf(socket_->peer, sizeof socket_->peer, "%s:%d", host, socket_->peer_port);
        }
        else
        {
            inet_ntop(AF_INET6, (void *)&ipv6->sin6_addr, host, sizeof socket_->peer_host);
            snprintf(socket_->peer, sizeof socket_->peer, "[%s]:%d", host, socket_->peer_port);
        }
    }
    else { snprintf(socket_->peer, sizeof socket_->peer, "?"); }
}

static int64_t wrap(net_fd fd, const struct sockaddr *peer)
{
    net_socket *socket_ = calloc(1, sizeof *socket_);
    if (!socket_) { chi_trap("out of memory", 13); }
    socket_->fd = fd;
    if (peer) { describe_address(peer, socket_); }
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

static struct addrinfo *resolve_as(chi_string *host, int64_t port, int passive, int type, int family, int flags);
static struct addrinfo *resolve(chi_string *host, int64_t port, int passive) { return resolve_as(host, port, passive, SOCK_STREAM, AF_UNSPEC, 0); }

static struct addrinfo *resolve_as(chi_string *host, int64_t port, int passive, int type, int family, int flags)
{
    if (port < 0 || port > 65535) { chi_set_status(status_address, "the port must be from 0 to 65535"); return NULL; }
    char *name = host_text(host);
    if (!name) { chi_set_status(status_address, "the host name has a NUL character"); return NULL; }
    char service[8];
    snprintf(service, sizeof service, "%d", (int)port);
    struct addrinfo hints = { 0 }, *addresses = NULL;
    hints.ai_family = family;
    hints.ai_socktype = type;
    hints.ai_flags = (passive ? AI_PASSIVE : 0) | flags;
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

static const char *tls_message(net_socket *socket_);

static void wait_failed(net_socket *socket_, int waited, int error)
{
    if (waited == wait_tls) { chi_set_status(status_tls, tls_message(socket_)); }
    else if (waited == wait_timeout) { chi_set_status(status_timeout, "it timed out"); }
    else if (waited == wait_closed) { chi_set_status(status_closed, "it's closed"); }
    else { fail(is_timeout(error) ? status_timeout : status_other, error); }
}

/* Receives up to `wanted` bytes from the socket itself: the count, 0 at the end, or -1 with
   `error` and `waited` saying why. Called without the baton. */
static int raw_receive(net_socket *socket_, char *buffer, size_t wanted, int64_t deadline, int *error, int *waited)
{
    for (;;)
    {
        int count = (int)recv(socket_->fd, buffer, (int)wanted, 0);
        if (count >= 0) { return count; }
        *error = net_error();
        if (!would_block(*error)) { *waited = wait_error; return -1; }
        *waited = wait_for(socket_, POLLIN, deadline);
        if (*waited != wait_ready) { return -1; }
    }
}

/* Sends every byte through the socket itself: 1, or 0 with `error` and `waited` saying why. */
static int raw_send(net_socket *socket_, const char *data, size_t length, int64_t deadline, int *error, int *waited)
{
    size_t sent = 0;
    while (sent < length)
    {
        size_t chunk = length - sent > 1 << 30 ? 1 << 30 : length - sent;
#if defined(MSG_NOSIGNAL)
        int count = (int)send(socket_->fd, data + sent, (int)chunk, MSG_NOSIGNAL);
#else
        int count = (int)send(socket_->fd, data + sent, (int)chunk, 0);
#endif
        if (count >= 0) { sent += (size_t)count; continue; }
        *error = net_error();
        if (!would_block(*error)) { *waited = wait_error; return 0; }
        *waited = wait_for(socket_, POLLOUT, deadline);
        if (*waited != wait_ready) { return 0; }
    }
    return 1;
}

/* TLS (21.3): Schannel on Windows, and on Linux and macOS the system's OpenSSL 3, loaded when
   the first TLS connection is made. Each call into the TLS library holds the session's lock,
   but waiting for the network doesn't, so one task can read while another writes. */
typedef struct
{
#ifdef _WIN32
    /* `lock` guards Schannel's context; `send_lock` keeps whole records together on the socket
       when a reply to the server, sent while reading, meets a write. */
    CRITICAL_SECTION lock, send_lock;
    CredHandle credentials;
    CtxtHandle context;
    int has_context;
    SecPkgContext_StreamSizes sizes;
    char *encrypted;
    size_t encrypted_length, encrypted_capacity;
    char *plain;
    size_t plain_start, plain_length, plain_capacity;
    int finished;
#else
    pthread_mutex_t lock;
    void *context, *ssl;
#endif
    char message[200];
} tls_state;

static const char *tls_message(net_socket *socket_)
{
    tls_state *tls = socket_->tls;
    return tls && tls->message[0] ? tls->message : "the TLS session failed";
}

#ifdef _WIN32
static void tls_lock(tls_state *tls) { EnterCriticalSection(&tls->lock); }
static void tls_unlock(tls_state *tls) { LeaveCriticalSection(&tls->lock); }

static void tls_explain(tls_state *tls, SECURITY_STATUS status)
{
    const char *reason;
    switch ((unsigned long)status)
    {
        case 0x80090325: reason = "the server's certificate isn't issued by a trusted authority"; break;
        case 0x80090322: case 0x800B010F: reason = "the server's certificate is for another host"; break;
        case 0x80090328: case 0x800B0101: reason = "the server's certificate has expired"; break;
        case 0x80090331: reason = "the server and this computer have no TLS version or cipher in common"; break;
        case 0x80090326: reason = "the server's answer isn't valid TLS"; break;
        default: reason = NULL;
    }
    if (reason) { snprintf(tls->message, sizeof tls->message, "%s", reason); }
    else { snprintf(tls->message, sizeof tls->message, "TLS failed with Schannel error 0x%08lx", (unsigned long)status); }
}

static void grow_bytes(char **bytes, size_t *capacity, size_t needed)
{
    if (needed <= *capacity) { return; }
    size_t size = *capacity ? *capacity : 16384;
    while (size < needed) { size *= 2; }
    char *grown = realloc(*bytes, size);
    if (!grown) { chi_trap("out of memory", 13); }
    *bytes = grown;
    *capacity = size;
}

/* Reads more encrypted bytes from the socket: the count, 0 at the end, -1 on errors. */
static int tls_fill(net_socket *socket_, tls_state *tls, int64_t deadline, int *error, int *waited)
{
    grow_bytes(&tls->encrypted, &tls->encrypted_capacity, tls->encrypted_length + 16384);
    int count = raw_receive(socket_, tls->encrypted + tls->encrypted_length, tls->encrypted_capacity - tls->encrypted_length, deadline, error, waited);
    if (count > 0) { tls->encrypted_length += (size_t)count; }
    return count;
}

static const DWORD tls_flags = ISC_REQ_SEQUENCE_DETECT | ISC_REQ_REPLAY_DETECT | ISC_REQ_CONFIDENTIALITY | ISC_REQ_ALLOCATE_MEMORY | ISC_REQ_STREAM | ISC_REQ_EXTENDED_ERROR;

/* Runs the handshake from the client's side (also after DecryptMessage asks for it again, as
   TLS 1.3 does for messages such as new session tickets): sends what Schannel produces and
   feeds it what the server sends, until the session is established. */
static int tls_negotiate(net_socket *socket_, tls_state *tls, const wchar_t *host, int64_t deadline, int *error, int *waited)
{
    for (;;)
    {
        SecBuffer input[2] = { { (ULONG)tls->encrypted_length, SECBUFFER_TOKEN, tls->encrypted }, { 0, SECBUFFER_EMPTY, NULL } };
        SecBuffer output[1] = { { 0, SECBUFFER_TOKEN, NULL } };
        SecBufferDesc input_description = { SECBUFFER_VERSION, 2, input }, output_description = { SECBUFFER_VERSION, 1, output };
        ULONG attributes = 0;
        tls_lock(tls);
        SECURITY_STATUS status = InitializeSecurityContextW(&tls->credentials, tls->has_context ? &tls->context : NULL, (SEC_WCHAR *)host, tls_flags, 0, 0,
            tls->has_context ? &input_description : NULL, 0, tls->has_context ? NULL : &tls->context, &output_description, &attributes, NULL);
        int first = !tls->has_context;
        tls->has_context = 1;
        tls_unlock(tls);
        if (output[0].cbBuffer > 0 && output[0].pvBuffer)
        {
            EnterCriticalSection(&tls->send_lock);
            int sent = raw_send(socket_, output[0].pvBuffer, output[0].cbBuffer, deadline, error, waited);
            LeaveCriticalSection(&tls->send_lock);
            FreeContextBuffer(output[0].pvBuffer);
            if (!sent) { return 0; }
        }
        if (status == SEC_E_INCOMPLETE_MESSAGE)
        {
            int count = tls_fill(socket_, tls, deadline, error, waited);
            if (count <= 0) { if (count == 0) { snprintf(tls->message, sizeof tls->message, "the server closed the connection during the TLS handshake"); *waited = wait_tls; } return 0; }
            continue;
        }
        if (status == SEC_E_OK || status == SEC_I_CONTINUE_NEEDED || status == SEC_I_INCOMPLETE_CREDENTIALS)
        {
            if (!first)
            {
                /* What Schannel didn't use belongs to the next message. */
                size_t extra = input[1].BufferType == SECBUFFER_EXTRA ? input[1].cbBuffer : 0;
                memmove(tls->encrypted, tls->encrypted + tls->encrypted_length - extra, extra);
                tls->encrypted_length = extra;
            }
            if (status == SEC_E_OK) { return 1; }
            if (status == SEC_I_CONTINUE_NEEDED && tls->encrypted_length == 0)
            {
                int count = tls_fill(socket_, tls, deadline, error, waited);
                if (count <= 0) { if (count == 0) { snprintf(tls->message, sizeof tls->message, "the server closed the connection during the TLS handshake"); *waited = wait_tls; } return 0; }
            }
            continue;
        }
        tls_explain(tls, status);
        *waited = wait_tls;
        return 0;
    }
}

static int tls_start(net_socket *socket_, tls_state *tls, const char *host, int verify, int64_t deadline, int *error, int *waited)
{
    InitializeCriticalSection(&tls->lock);
    InitializeCriticalSection(&tls->send_lock);
    DWORD flags = SCH_CRED_NO_DEFAULT_CREDS | SCH_USE_STRONG_CRYPTO | (verify ? SCH_CRED_AUTO_CRED_VALIDATION : SCH_CRED_MANUAL_CRED_VALIDATION);
    /* SCH_CREDENTIALS allows TLS 1.3 (Windows 10 1809 and later); SCHANNEL_CRED, for older
       systems, stops at TLS 1.2. */
    SCH_CREDENTIALS modern = { 0 };
    modern.dwVersion = SCH_CREDENTIALS_VERSION;
    modern.dwFlags = flags;
    SCHANNEL_CRED legacy = { 0 };
    legacy.dwVersion = SCHANNEL_CRED_VERSION;
    legacy.dwFlags = flags;
    if (AcquireCredentialsHandleW(NULL, (SEC_WCHAR *)UNISP_NAME_W, SECPKG_CRED_OUTBOUND, NULL, &modern, NULL, NULL, &tls->credentials, NULL) != SEC_E_OK
        && AcquireCredentialsHandleW(NULL, (SEC_WCHAR *)UNISP_NAME_W, SECPKG_CRED_OUTBOUND, NULL, &legacy, NULL, NULL, &tls->credentials, NULL) != SEC_E_OK)
    {
        snprintf(tls->message, sizeof tls->message, "Windows couldn't start a TLS session");
        *waited = wait_tls;
        return 0;
    }
    int size = MultiByteToWideChar(CP_UTF8, 0, host, -1, NULL, 0);
    wchar_t *wide = malloc(sizeof(wchar_t) * (size_t)(size > 0 ? size : 1));
    if (!wide) { chi_trap("out of memory", 13); }
    if (size <= 0 || !MultiByteToWideChar(CP_UTF8, 0, host, -1, wide, size)) { wide[0] = 0; }
    int done = tls_negotiate(socket_, tls, wide, deadline, error, waited);
    free(wide);
    if (done && QueryContextAttributesW(&tls->context, SECPKG_ATTR_STREAM_SIZES, &tls->sizes) != SEC_E_OK)
    {
        snprintf(tls->message, sizeof tls->message, "Windows couldn't size TLS messages");
        *waited = wait_tls;
        return 0;
    }
    return done;
}

static int tls_receive(net_socket *socket_, char *buffer, size_t wanted, int64_t deadline, int *error, int *waited)
{
    tls_state *tls = socket_->tls;
    for (;;)
    {
        if (tls->plain_length > tls->plain_start)
        {
            size_t count = tls->plain_length - tls->plain_start < wanted ? tls->plain_length - tls->plain_start : wanted;
            memcpy(buffer, tls->plain + tls->plain_start, count);
            tls->plain_start += count;
            return (int)count;
        }
        tls->plain_start = tls->plain_length = 0;
        if (tls->finished) { return 0; }
        if (tls->encrypted_length > 0)
        {
            SecBuffer buffers[4] = { { (ULONG)tls->encrypted_length, SECBUFFER_DATA, tls->encrypted }, { 0, SECBUFFER_EMPTY, NULL }, { 0, SECBUFFER_EMPTY, NULL }, { 0, SECBUFFER_EMPTY, NULL } };
            SecBufferDesc description = { SECBUFFER_VERSION, 4, buffers };
            tls_lock(tls);
            SECURITY_STATUS status = DecryptMessage(&tls->context, &description, 0, NULL);
            tls_unlock(tls);
            if (status == SEC_E_OK || status == SEC_I_RENEGOTIATE || status == SEC_I_CONTEXT_EXPIRED)
            {
                SecBuffer *data = NULL, *extra = NULL;
                for (int i = 1; i < 4; i++)
                {
                    if (buffers[i].BufferType == SECBUFFER_DATA) { data = &buffers[i]; }
                    if (buffers[i].BufferType == SECBUFFER_EXTRA) { extra = &buffers[i]; }
                }
                if (data && data->cbBuffer > 0)
                {
                    grow_bytes(&tls->plain, &tls->plain_capacity, data->cbBuffer);
                    memcpy(tls->plain, data->pvBuffer, data->cbBuffer);
                    tls->plain_length = data->cbBuffer;
                }
                size_t leftover = extra ? extra->cbBuffer : 0;
                memmove(tls->encrypted, tls->encrypted + tls->encrypted_length - leftover, leftover);
                tls->encrypted_length = leftover;
                if (status == SEC_I_CONTEXT_EXPIRED) { tls->finished = 1; }
                if (status == SEC_I_RENEGOTIATE && !tls_negotiate(socket_, tls, NULL, deadline, error, waited)) { return -1; }
                continue;
            }
            if (status != SEC_E_INCOMPLETE_MESSAGE)
            {
                tls_explain(tls, status);
                *waited = wait_tls;
                return -1;
            }
        }
        int count = tls_fill(socket_, tls, deadline, error, waited);
        if (count <= 0) { return count; }
    }
}

static int tls_send(net_socket *socket_, const char *data, size_t length, int64_t deadline, int *error, int *waited)
{
    tls_state *tls = socket_->tls;
    size_t header = tls->sizes.cbHeader, trailer = tls->sizes.cbTrailer, most = tls->sizes.cbMaximumMessage;
    char *message = malloc(header + most + trailer);
    if (!message) { chi_trap("out of memory", 13); }
    int sent = 1;
    while (length > 0 && sent)
    {
        size_t chunk = length < most ? length : most;
        memcpy(message + header, data, chunk);
        SecBuffer buffers[4] = { { (ULONG)header, SECBUFFER_STREAM_HEADER, message }, { (ULONG)chunk, SECBUFFER_DATA, message + header },
            { (ULONG)trailer, SECBUFFER_STREAM_TRAILER, message + header + chunk }, { 0, SECBUFFER_EMPTY, NULL } };
        SecBufferDesc description = { SECBUFFER_VERSION, 4, buffers };
        EnterCriticalSection(&tls->send_lock);
        tls_lock(tls);
        SECURITY_STATUS status = EncryptMessage(&tls->context, 0, &description, 0);
        tls_unlock(tls);
        if (status != SEC_E_OK)
        {
            LeaveCriticalSection(&tls->send_lock);
            tls_explain(tls, status);
            *waited = wait_tls;
            sent = 0;
            break;
        }
        sent = raw_send(socket_, message, buffers[0].cbBuffer + buffers[1].cbBuffer + buffers[2].cbBuffer, deadline, error, waited);
        LeaveCriticalSection(&tls->send_lock);
        data += chunk;
        length -= chunk;
    }
    free(message);
    return sent;
}

/* Tells the server the session is ending (a TLS close_notify), without waiting. */
static void tls_close_notify(net_socket *socket_)
{
    tls_state *tls = socket_->tls;
    DWORD type = SCHANNEL_SHUTDOWN;
    SecBuffer token = { sizeof type, SECBUFFER_TOKEN, &type };
    SecBufferDesc description = { SECBUFFER_VERSION, 1, &token };
    SecBuffer output[1] = { { 0, SECBUFFER_TOKEN, NULL } };
    SecBufferDesc output_description = { SECBUFFER_VERSION, 1, output };
    ULONG attributes = 0;
    tls_lock(tls);
    if (ApplyControlToken(&tls->context, &description) == SEC_E_OK)
    { (void)InitializeSecurityContextW(&tls->credentials, &tls->context, NULL, tls_flags, 0, 0, NULL, 0, NULL, &output_description, &attributes, NULL); }
    tls_unlock(tls);
    if (output[0].pvBuffer)
    {
        (void)send(socket_->fd, output[0].pvBuffer, (int)output[0].cbBuffer, 0);
        FreeContextBuffer(output[0].pvBuffer);
    }
}

static void tls_free(void *state)
{
    tls_state *tls = state;
    if (tls->has_context) { DeleteSecurityContext(&tls->context); }
    if (tls->credentials.dwLower || tls->credentials.dwUpper) { FreeCredentialsHandle(&tls->credentials); }
    DeleteCriticalSection(&tls->lock);
    DeleteCriticalSection(&tls->send_lock);
    free(tls->encrypted);
    free(tls->plain);
    free(tls);
}
#else
static void tls_lock(tls_state *tls) { pthread_mutex_lock(&tls->lock); }
static void tls_unlock(tls_state *tls) { pthread_mutex_unlock(&tls->lock); }

/* OpenSSL 3, from the system on Linux and from Homebrew on macOS. */
static struct
{
    int loaded;
    const void *(*client_method)(void);
    void *(*context_new)(const void *);
    void (*context_free)(void *);
    int (*default_paths)(void *);
    uint64_t (*set_options)(void *, uint64_t);
    void (*set_verify)(void *, int, void *);
    void *(*ssl_new)(void *);
    void (*ssl_free)(void *);
    int (*set_fd)(void *, int);
    long (*control)(void *, int, long, void *);
    int (*set_host)(void *, const char *);
    int (*connect)(void *);
    int (*read)(void *, void *, int);
    int (*write)(void *, const void *, int);
    int (*get_error)(const void *, int);
    int (*shutdown)(void *);
    long (*verify_result)(const void *);
    unsigned long (*error)(void);
    void (*error_text)(unsigned long, char *, size_t);
    const char *(*verify_text)(long);
} openssl;

/* Called with the baton held, so it runs once. */
static int load_openssl(void)
{
    if (openssl.loaded) { return openssl.loaded > 0; }
#ifdef __APPLE__
    const char *names[] = { "/opt/homebrew/opt/openssl@3/lib/libssl.3.dylib", "/usr/local/opt/openssl@3/lib/libssl.3.dylib", "libssl.3.dylib" };
#else
    const char *names[] = { "libssl.so.3", "libssl.so" };
#endif
    void *library = NULL;
    for (size_t i = 0; i < sizeof names / sizeof names[0] && !library; i++) { library = dlopen(names[i], RTLD_NOW | RTLD_LOCAL); }
    openssl.loaded = -1;
    if (!library) { return 0; }
#define CHI_SSL(field, symbol) if (!(*(void **)&openssl.field = dlsym(library, symbol))) { return 0; }
    CHI_SSL(client_method, "TLS_client_method")
    CHI_SSL(context_new, "SSL_CTX_new")
    CHI_SSL(context_free, "SSL_CTX_free")
    CHI_SSL(default_paths, "SSL_CTX_set_default_verify_paths")
    CHI_SSL(set_options, "SSL_CTX_set_options")
    CHI_SSL(set_verify, "SSL_CTX_set_verify")
    CHI_SSL(ssl_new, "SSL_new")
    CHI_SSL(ssl_free, "SSL_free")
    CHI_SSL(set_fd, "SSL_set_fd")
    CHI_SSL(control, "SSL_ctrl")
    CHI_SSL(set_host, "SSL_set1_host")
    CHI_SSL(connect, "SSL_connect")
    CHI_SSL(read, "SSL_read")
    CHI_SSL(write, "SSL_write")
    CHI_SSL(get_error, "SSL_get_error")
    CHI_SSL(shutdown, "SSL_shutdown")
    CHI_SSL(verify_result, "SSL_get_verify_result")
    CHI_SSL(error, "ERR_get_error")
    CHI_SSL(error_text, "ERR_error_string_n")
    CHI_SSL(verify_text, "X509_verify_cert_error_string")
#undef CHI_SSL
    openssl.loaded = 1;
    return 1;
}

enum { ssl_want_read = 2, ssl_want_write = 3, ssl_syscall = 5, ssl_zero_return = 6 };

static void tls_explain(tls_state *tls)
{
    long verified = openssl.verify_result(tls->ssl);
    if (verified != 0) { snprintf(tls->message, sizeof tls->message, "the server's certificate isn't valid: %s", openssl.verify_text(verified)); return; }
    unsigned long code = openssl.error();
    char text[160] = "the TLS session failed";
    if (code) { openssl.error_text(code, text, sizeof text); }
    snprintf(tls->message, sizeof tls->message, "%s", text);
}

/* Waits for what an OpenSSL call that didn't finish asked for; 1 to try it again. */
static int tls_wait(net_socket *socket_, tls_state *tls, int result, int64_t deadline, int *error, int *waited)
{
    int reason = openssl.get_error(tls->ssl, result);
    if (reason == ssl_want_read || reason == ssl_want_write)
    {
        *waited = wait_for(socket_, reason == ssl_want_read ? POLLIN : POLLOUT, deadline);
        return *waited == wait_ready;
    }
    *error = errno;
    tls_explain(tls);
    *waited = wait_tls;
    return 0;
}

static int tls_start(net_socket *socket_, tls_state *tls, const char *host, int verify, int64_t deadline, int *error, int *waited)
{
    pthread_mutex_init(&tls->lock, NULL);
    tls->context = openssl.context_new(openssl.client_method());
    if (!tls->context) { snprintf(tls->message, sizeof tls->message, "OpenSSL couldn't start a TLS session"); *waited = wait_tls; return 0; }
    /* A server that closes the connection without TLS's close_notify, as many do after
       `Connection: close`, ends the stream as it does with Schannel, rather than failing. */
    (void)openssl.set_options(tls->context, (uint64_t)1 << 7);
    openssl.set_verify(tls->context, verify ? 1 : 0, NULL);
    if (verify) { (void)openssl.default_paths(tls->context); }
    tls->ssl = openssl.ssl_new(tls->context);
    if (!tls->ssl || !openssl.set_fd(tls->ssl, socket_->fd))
    { snprintf(tls->message, sizeof tls->message, "OpenSSL couldn't start a TLS session"); *waited = wait_tls; return 0; }
    /* The server's name for SNI and for checking its certificate, unless it's an address. */
    struct in6_addr address;
    int literal = inet_pton(AF_INET, host, &address) == 1 || inet_pton(AF_INET6, host, &address) == 1;
    if (!literal) { (void)openssl.control(tls->ssl, 55, 0, (void *)host); }
    if (verify) { (void)openssl.set_host(tls->ssl, host); }
    for (;;)
    {
        tls_lock(tls);
        int result = openssl.connect(tls->ssl);
        tls_unlock(tls);
        if (result == 1) { return 1; }
        if (!tls_wait(socket_, tls, result, deadline, error, waited)) { return 0; }
    }
}

static int tls_receive(net_socket *socket_, char *buffer, size_t wanted, int64_t deadline, int *error, int *waited)
{
    tls_state *tls = socket_->tls;
    for (;;)
    {
        tls_lock(tls);
        int count = openssl.read(tls->ssl, buffer, (int)(wanted > 1 << 30 ? 1 << 30 : wanted));
        int reason = count > 0 ? 0 : openssl.get_error(tls->ssl, count);
        tls_unlock(tls);
        if (count > 0) { return count; }
        /* The end of the stream, with or without a close_notify. */
        if (reason == ssl_zero_return || (reason == ssl_syscall && count == 0)) { return 0; }
        if (reason == ssl_want_read || reason == ssl_want_write)
        {
            *waited = wait_for(socket_, reason == ssl_want_read ? POLLIN : POLLOUT, deadline);
            if (*waited != wait_ready) { return -1; }
            continue;
        }
        *error = errno;
        tls_explain(tls);
        *waited = wait_tls;
        return -1;
    }
}

static int tls_send(net_socket *socket_, const char *data, size_t length, int64_t deadline, int *error, int *waited)
{
    tls_state *tls = socket_->tls;
    size_t sent = 0;
    while (sent < length)
    {
        size_t chunk = length - sent > 1 << 30 ? 1 << 30 : length - sent;
        tls_lock(tls);
        int count = openssl.write(tls->ssl, data + sent, (int)chunk);
        int reason = count > 0 ? 0 : openssl.get_error(tls->ssl, count);
        tls_unlock(tls);
        if (count > 0) { sent += (size_t)count; continue; }
        if (reason == ssl_want_read || reason == ssl_want_write)
        {
            *waited = wait_for(socket_, reason == ssl_want_read ? POLLIN : POLLOUT, deadline);
            if (*waited != wait_ready) { return 0; }
            continue;
        }
        *error = errno;
        tls_explain(tls);
        *waited = wait_tls;
        return 0;
    }
    return 1;
}

static void tls_close_notify(net_socket *socket_)
{
    tls_state *tls = socket_->tls;
    tls_lock(tls);
    (void)openssl.shutdown(tls->ssl);
    tls_unlock(tls);
}

static void tls_free(void *state)
{
    tls_state *tls = state;
    if (tls->ssl) { openssl.ssl_free(tls->ssl); }
    if (tls->context) { openssl.context_free(tls->context); }
    pthread_mutex_destroy(&tls->lock);
    free(tls);
}
#endif

/* Connects as chi_net_connect does, then starts TLS with `host` as the server's name, checking
   its certificate unless `verify` is 0. */
int64_t chi_net_connect_tls(chi_string *host, int64_t port, int64_t timeout_ms, int32_t verify)
{
#ifndef _WIN32
    net_start();
    if (!load_openssl())
    {
        chi_set_status(status_tls,
#ifdef __APPLE__
            "TLS needs OpenSSL 3 from Homebrew (brew install openssl@3)");
#else
            "TLS needs OpenSSL 3 (libssl.so.3), which wasn't found");
#endif
        return 0;
    }
#endif
    int64_t handle = chi_net_connect(host, port, timeout_ms);
    if (!handle) { return 0; }
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    tls_state *tls = calloc(1, sizeof *tls);
    if (!tls) { chi_trap("out of memory", 13); }
    char *name = host_text(host);
    int64_t deadline = timeout_ms > 0 ? chi_time_monotonic() + timeout_ms * 1000000 : 0;
    int error = 0, waited = wait_ready;
    begin_wait(socket_);
    int started = tls_start(socket_, tls, name ? name : "", verify, deadline, &error, &waited);
    end_wait(socket_);
    free(name);
    socket_->tls = tls;
    if (!started && waited == wait_error && !is_timeout(error))
    {
        /* The server reset or dropped the connection instead of answering: TLS isn't what it speaks. */
        const char *text = describe(error);
        snprintf(tls->message, sizeof tls->message, "the connection broke during the TLS handshake (%s)", text ? text : "socket error");
        waited = wait_tls;
    }
    if (!started)
    {
        wait_failed(socket_, waited, error);
        chi_net_free(handle);
        return 0;
    }
    return handle;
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
    int error = 0, waited = wait_ready;
    begin_wait(socket_);
    int count = socket_->tls ? tls_receive(socket_, socket_->pending + socket_->length, wanted, deadline, &error, &waited)
                             : raw_receive(socket_, socket_->pending + socket_->length, wanted, deadline, &error, &waited);
    end_wait(socket_);
    if (count < 0)
    {
        wait_failed(socket_, waited, error);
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
    int error = 0, waited = wait_ready;
    int64_t deadline = deadline_of(socket_);
    begin_wait(socket_);
    int sent = socket_->tls ? tls_send(socket_, copy, length, deadline, &error, &waited) : raw_send(socket_, copy, length, deadline, &error, &waited);
    end_wait(socket_);
    free(copy);
    if (!sent) { wait_failed(socket_, waited, error); return 0; }
    return 1;
}

/* Tells the other side nothing more is coming, while still reading what it sends. */
void chi_net_finish(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    if (socket_->fd == NET_INVALID || socket_->closed) { return; }
    if (socket_->tls) { tls_close_notify(socket_); }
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
    if (socket_->tls) { tls_free(socket_->tls); }
    if (socket_->fd != NET_INVALID) { net_close_fd(socket_->fd); }
    free(socket_->pending);
    free(socket_);
}

/* UDP (21.3): a socket bound to `host` and `port` (empty and 0 for any), which sends and receives
   whole datagrams. With an empty host it's an IPv6 socket that also takes IPv4, where the
   system has IPv6. */
int64_t chi_net_udp(chi_string *host, int64_t port)
{
    net_start();
    chi_set_status(status_ok, "");
    int any = host->byte_length == 0;
    struct addrinfo *addresses = resolve_as(host, port, 1, SOCK_DGRAM, any ? AF_INET6 : AF_UNSPEC, 0);
    if (!addresses && any) { addresses = resolve_as(host, port, 1, SOCK_DGRAM, AF_INET, 0); }
    if (!addresses) { return 0; }
    net_fd bound = NET_INVALID;
    int error = 0, family = 0;
    for (struct addrinfo *address = addresses; address && bound == NET_INVALID; address = address->ai_next)
    {
        net_fd fd = socket(address->ai_family, address->ai_socktype, address->ai_protocol);
        if (fd == NET_INVALID) { error = net_error(); continue; }
        int off = 0;
        if (address->ai_family == AF_INET6) { setsockopt(fd, IPPROTO_IPV6, IPV6_V6ONLY, (const char *)&off, sizeof off); }
        if (bind(fd, address->ai_addr, (int)address->ai_addrlen) != 0)
        {
            error = net_error();
            net_close_fd(fd);
            continue;
        }
#ifdef _WIN32
        /* Windows otherwise reports an earlier datagram's "port unreachable" as a reset of the next receive. */
        BOOL report = FALSE;
        DWORD returned = 0;
        WSAIoctl(fd, _WSAIOW(IOC_VENDOR, 12), &report, sizeof report, NULL, 0, &returned, NULL, NULL);
#endif
        set_blocking(fd, 0);
        family = address->ai_family;
        bound = fd;
    }
    freeaddrinfo(addresses);
    if (bound == NET_INVALID)
    {
        fail(error == NET_IN_USE ? status_exists : status_other, error);
        return 0;
    }
    int64_t handle = wrap(bound, NULL);
    ((net_socket *)(intptr_t)handle)->family = family;
    return handle;
}

/* Sends `bytes` as one datagram to `host` and `port`. */
int64_t chi_net_send_to(int64_t handle, chi_list *bytes, chi_string *host, int64_t port)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(socket_)) { return 0; }
    /* An IPv6 socket reaches IPv4 hosts through mapped addresses. */
    struct addrinfo *addresses = resolve_as(host, port, 0, SOCK_DGRAM, socket_->family, socket_->family == AF_INET6 ? AI_V4MAPPED : 0);
    if (!addresses) { return 0; }
    size_t length = (size_t)chi_list_length(bytes);
    char *copy = malloc(length ? length : 1);
    if (!copy) { chi_trap("out of memory", 13); }
    memcpy(copy, chi_list_data(bytes), length);
    int64_t deadline = deadline_of(socket_);
    int error = 0, waited = wait_ready;
    int sent = -1;
    begin_wait(socket_);
    for (;;)
    {
        sent = (int)sendto(socket_->fd, copy, (int)length, 0, addresses->ai_addr, (int)addresses->ai_addrlen);
        if (sent >= 0) { break; }
        error = net_error();
        if (!would_block(error)) { break; }
        waited = wait_for(socket_, POLLOUT, deadline);
        if (waited != wait_ready) { break; }
    }
    end_wait(socket_);
    free(copy);
    freeaddrinfo(addresses);
    if (sent < 0) { wait_failed(socket_, waited, error); return 0; }
    return 1;
}

/* The next datagram, up to `limit` bytes of it, waiting until one comes; its sender becomes the
   socket's peer (chi_net_peer_host and chi_net_peer_port). */
chi_list *chi_net_receive_from(int64_t handle, int64_t limit)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    chi_set_status(status_ok, "");
    if (closed_status(socket_)) { return chi_bytes_new("", 0); }
    if (limit <= 0 || limit > 65536) { limit = 65536; }
    char *buffer = malloc((size_t)limit);
    if (!buffer) { chi_trap("out of memory", 13); }
    struct sockaddr_storage sender;
    socklen_t size = sizeof sender;
    int64_t deadline = deadline_of(socket_);
    int count = -1, error = 0, waited = wait_ready;
    begin_wait(socket_);
    for (;;)
    {
        size = sizeof sender;
        count = (int)recvfrom(socket_->fd, buffer, (int)limit, 0, (struct sockaddr *)&sender, &size);
        if (count >= 0) { break; }
        error = net_error();
#ifdef _WIN32
        /* A datagram longer than the buffer arrives cut short, as on other systems. */
        if (error == WSAEMSGSIZE) { count = (int)limit; break; }
#endif
        if (!would_block(error)) { break; }
        waited = wait_for(socket_, POLLIN, deadline);
        if (waited != wait_ready) { break; }
    }
    end_wait(socket_);
    if (count < 0)
    {
        free(buffer);
        wait_failed(socket_, waited, error);
        return chi_bytes_new("", 0);
    }
    describe_address((struct sockaddr *)&sender, socket_);
    chi_list *bytes = chi_bytes_new(buffer, count);
    free(buffer);
    return bytes;
}

chi_string *chi_net_peer_host(int64_t handle)
{
    net_socket *socket_ = (net_socket *)(intptr_t)handle;
    return chi_string_new(socket_->peer_host, (int64_t)strlen(socket_->peer_host));
}

int64_t chi_net_peer_port(int64_t handle) { return ((net_socket *)(intptr_t)handle)->peer_port; }
