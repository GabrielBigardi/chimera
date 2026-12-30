# The standard library

Modules are imported by name, as in `import std.fs`, and used through it: `fs.read(path)`. `std.prelude` is always available. Strings, numbers, lists, maps and the other built-in types are described in [Built-in types and functions](builtins.md).

- [`std.args`](std.args.md) — Command-line arguments: flags such as `-v` and `--verbose`, options with values such as `--name Ana`, `--name=Ana`, `-n Ana` or `-nAna`, and positional arguments.
- [`std.c`](std.c.md) — C's types and standard library, for calling C code.
- [`std.compress`](std.compress.md) — Compressed data in the formats the web and most tools use: gzip (`.gz` files, HTTP's `gzip` encoding), zlib (PNG, HTTP's `deflate` encoding) and raw DEFLATE.
- [`std.csv`](std.csv.md) — Comma-separated values (RFC 4180): fields in double quotes can hold separators, line breaks and doubled `""` quotes.
- [`std.encoding`](std.encoding.md) — Bytes written as text, in hexadecimal or base64, and read back.
- [`std.env`](std.env.md) — The program's surroundings: environment variables, the program's own path, the directory it runs in, and the operating system.
- [`std.fs`](std.fs.md) — Files and directories: reading and writing whole files as text or bytes, `File` for reading and writing a part at a time, listing, creating and removing directories, and copying, renaming and measuring files.
- [`std.hash`](std.hash.md) — Message digests and checksums of bytes.
- [`std.http`](std.http.md) — HTTP and HTTPS requests, and HTTP and HTTPS servers.
- [`std.io`](std.io.md) — Standard input, by lines or bytes, and standard output, by any text or bytes.
- [`std.json`](std.json.md) — JSON of any shape: `parse` reads JSON text into a `JsonValue`, and `format` writes one.
- [`std.math`](std.math.md) — Mathematical constants, and functions of floats: square roots and powers, rounding, trigonometry, exponentials and logarithms.
- [`std.net`](std.net.md) — TCP connections and listeners, optionally encrypted with TLS, and UDP sockets.
- [`std.path`](std.path.md) — Paths of files and directories, as text.
- [`std.prelude`](std.prelude.md) — Always available, with no import: `Outcome`, which `capture` returns, and `Iterator<T>`, which lets `for` loop over any type that implements it.
- [`std.process`](std.process.md) — Running other programs: `run` waits for one and gives back its output, and `start` runs one alongside this program, with pipes to talk to it.
- [`std.random`](std.random.md) — Random numbers.
- [`std.regex`](std.regex.md) — Regular expressions.
- [`std.sqlite`](std.sqlite.md) — SQLite databases: a file, or a database in memory, that SQL reads and changes.
- [`std.sync`](std.sync.md) — `Channel<T>`, a queue that tasks use to pass values to each other in order.
- [`std.time`](std.time.md) — Time: the current wall-clock `Instant`, `Duration`s, calendar dates and times (`DateTime`) in UTC, local time or any offset, `sleep`, and `stopwatch`, a clock for timing work.
