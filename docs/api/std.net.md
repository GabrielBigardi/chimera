# Module `std.net`

TCP connections and listeners, optionally encrypted with TLS, and UDP sockets. Waiting to
connect, accept, read or write blocks only the task that waits, so a server can `spawn` a task
for each connection. WebAssembly programs have no sockets: there every call throws `Failed`.

## `export enum NetError impl Error`

Failures of connections and sockets.

- `BadAddress(host: string, reason: string)`: The host name couldn't be looked up, or the port isn't from 0 to 65535.
- `CouldNotConnect(host: string, port: int, reason: string)`
- `AddressInUse(port: int)`: Another program, or another listener, already has the port.
- `TimedOut`
- `Closed`: The connection or listener was closed, by this program or, while writing, by the other side.
- `Tls(reason: string)`: The TLS session couldn't start or broke: the server's certificate isn't trusted or is for another host, the two sides share no TLS version, or what came isn't TLS; or a listener's certificate or key couldn't be used.
- `Failed(reason: string)`
- `message: string`: What went wrong, for people.

## `export struct Connection`

A TCP connection. Copies, such as one given to a spawned task, use the same connection, which
closes on `close()` or when the last copy goes away. One task at a time should read it, and
one at a time write it.

- `remoteAddress: string`: The other side's address and port, such as `127.0.0.1:8080` or `[::1]:8080`.
- `read(limit: int = 65536): u8[] or NetError`: Up to `limit` bytes, waiting until some arrive. Empty once the other side has finished sending and everything it sent has been read.
- `readAll(): u8[] or NetError`: Everything the other side sends until it finishes.
- `readLine(): string? or NetError`: The next line of UTF-8 text without its line break (`\n` or `\r\n`), or `null` once the other side has finished sending.
- `write(bytes: u8[]): void or NetError`
- `writeText(text: string): void or NetError`: Writes `text` as UTF-8.
- `writeLine(text: string): void or NetError`: Writes `text` and a line break.
- `setTimeout(seconds: float)`: Gives up on reads and writes that wait longer than `seconds`, with `NetError.TimedOut`; 0 waits as long as it takes, as connections do at first.
- `finishWriting()`: Tells the other side nothing more is coming, so its reads end, while this side can still read what it sends back.
- `close()`: Closes the connection. A task waiting to read or write it stops within a quarter of a second, with an error.

## `export struct Listener`

Accepts TCP connections on a port. Copies use the same listener, which closes on `close()`
or when the last copy goes away.

- `port: int`: The port it listens on: the one the system picked when `listen` was given port 0.
- `accept(): Connection or NetError`: Waits for the next connection.
- `close()`: Stops listening. A task waiting in `accept` stops within a quarter of a second, with an error.

## `export function connect(host: string, port: int, timeout: float = 30, tls: bool = false, verify: bool = true): Connection or NetError`

Connects to `port` on `host`, a name such as `example.com` or an address such as `127.0.0.1`,
giving up after `timeout` seconds (0 waits as long as the system does). With `tls`, what's
written and read is encrypted with TLS, as HTTPS does on port 443, and the server's
certificate must be valid for `host` and issued by an authority the system trusts, unless
`verify` is false (only for testing: anyone on the way could then read the connection).
TLS uses Schannel on Windows and the system's OpenSSL 3 on Linux and macOS.

## `export function listen(host: string, port: int, certificate: string = "", key: string = ""): Listener or NetError`

Listens for connections on `port` at `host`: `127.0.0.1` for this computer only, or an empty
host for every address it has. Port 0 lets the system pick a free port; see `Listener.port`.

With `certificate` and `key`, each connection is encrypted with TLS, as HTTPS's are, the
listener being the server. Both are PEM: the text itself, or the path of a file holding it,
such as `fullchain.pem` and `privkey.pem` from Let's Encrypt. A connection's TLS handshake
happens when it's first read or written, in the task serving it, so a slow client doesn't
hold up `accept`. On Linux and macOS, the system's OpenSSL 3 sends the certificates that
follow the server's in `certificate` too; on Windows, Schannel sends the chain Windows builds,
fetching intermediate authorities' certificates itself, and the key is in the user's key
store only while `listen` hands it to Schannel.

## `export struct Datagram`

A message that a UDP socket received.

- `bytes: u8[]`
- `host: string`: The sender's address, such as `127.0.0.1` or `::1`; reply with `send(bytes, host, port)`.
- `port: int`
- `text: string`: The message as text; bytes that aren't UTF-8 become U+FFFD.

## `export struct UdpSocket`

A UDP socket: whole messages, sent to any address and received from any, without a
connection. A message can be lost, arrive twice, or arrive out of order. Copies use the same
socket, which closes on `close()` or when the last copy goes away.

- `port: int`: The port it's bound to: the one the system picked when `udp` was given port 0.
- `send(bytes: u8[], host: string, port: int): void or NetError`: Sends `bytes` as one message to `port` on `host`.
- `sendText(text: string, host: string, port: int): void or NetError`: Sends `text` as UTF-8.
- `receive(limit: int = 65536): Datagram or NetError`: Waits for the next message, keeping up to `limit` bytes of it.
- `setTimeout(seconds: float)`: Gives up on waits longer than `seconds`, with `NetError.TimedOut`; 0 waits as long as it takes.
- `close()`: Closes the socket. A task waiting in `receive` stops within a quarter of a second.

## `export function udp(host: string = "", port: int = 0): UdpSocket or NetError`

A UDP socket bound to `port` at `host`: an empty host for every address, and port 0 to let the
system pick one, as a client usually does.
