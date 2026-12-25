# Module `std.http`

HTTP and HTTPS requests, and HTTP and HTTPS servers. A request waits for the whole response
while other tasks keep running; redirects are followed, and compressed responses are
decompressed. A server answers each connection in a task of its own. WebAssembly programs have
no network: there requests and servers throw errors saying so.

## `export enum HttpError impl Error`

Failures of a request. A response with an error status, such as 404, isn't a failure: check
`Response.ok` or `Response.status`.

- `InvalidUrl(url: string)`
- `CouldNotConnect(url: string, reason: string)`
- `TimedOut(url: string)`
- `Failed(url: string, reason: string)`
- `message: string`: What went wrong, for people.

## `export struct Response`

A server's answer: one that `request` received, or one a server's handler gives.

- `status: int`
- `body: string = ""`: The body as text; bytes that aren't UTF-8 become U+FFFD.
- `bytes: u8[] = []`: The body exactly as it arrived, for images, archives and other binary data. A server sends these bytes when there are any, and `body` otherwise.
- `headers: Map<string, string> = [:]`: Header names are lowercase; a header that appears more than once keeps its last value.
- `ok: bool`: Whether the status is a success, from 200 to 299.

## `export function get(url: string): Response or HttpError`

Gets `url`.

## `export function post(url: string, body: string, contentType: string = "application/json"): Response or HttpError`

Posts `body` to `url`, labelled with `contentType`.

## `export function request(method: string, url: string, body: string = "", headers: Map<string, string> = [:], timeout: float = 30, content: u8[] = []): Response or HttpError`

Sends any request, such as `PUT` or `DELETE`, giving up after `timeout` seconds. A non-empty
`content` is sent instead of `body`, for binary data.

## `export struct Request`

A request that a server received.

- `method: string`
- `path: string`: The path without its query, decoded, such as `/users/42`.
- `query: Map<string, string>`: The query's parameters, decoded: `?q=chimera+lang&page=2` gives `q` and `page`.
- `headers: Map<string, string>`: Header names are lowercase; a header that appears more than once keeps its last value.
- `body: string`: The body as text; bytes that aren't UTF-8 become U+FFFD.
- `bytes: u8[]`
- `version: string`: `HTTP/1.1` or `HTTP/1.0`.
- `remoteAddress: string`

## `export function text(body: string, status: int = 200): Response`

A text response, as `text/plain` in UTF-8.

## `export function html(body: string, status: int = 200): Response`

An HTML page.

## `export function json(body: string, status: int = 200): Response`

JSON text, such as `json.format(value)` writes.

## `export struct Server`

A server listening for HTTP/1.1 requests. Copies, such as one given to a task, are the same
server.

- `port: int`: The port it listens on: the one the system picked when `listen` was given port 0.
- `serve(handler: (Request) => Response)`: Answers every request with what `handler` returns, serving each connection in a task of its own, until `close()`. So `handler` can only use what can be sent to a task: values, and objects of a `shared class`. A handler can't throw: it answers errors with a response, such as `http.text("...", status: 500)`.
- `close()`: Stops listening and closes open connections, so `serve` returns.

## `export function listen(host: string, port: int, certificate: string = "", key: string = ""): Server or net.NetError`

Listens for HTTP requests on `port` at `host`: `127.0.0.1` for this computer only, or an
empty host for every address. Port 0 lets the system pick a free port; see `Server.port`.
With `certificate` and `key`, PEM text or the paths of PEM files, it serves HTTPS instead;
see `net.listen`.
