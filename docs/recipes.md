# Recipes

Short programs for common jobs, using the standard library. Each module is imported by name
(`import std.fs`) and used through it (`fs.read(path)`); the [API reference](api/index.md) lists
everything each one offers.

- [Files and directories](#files-and-directories)
- [Paths](#paths)
- [JSON](#json)
- [CSV](#csv)
- [Command-line arguments](#command-line-arguments)
- [Running other programs](#running-other-programs)
- [HTTP requests](#http-requests)
- [An HTTP server](#an-http-server)
- [TCP connections](#tcp-connections)
- [UDP messages](#udp-messages)
- [Regular expressions](#regular-expressions)
- [Hashes and encodings](#hashes-and-encodings)
- [Compression](#compression)
- [Dates and times](#dates-and-times)
- [Random numbers](#random-numbers)
- [Input and the environment](#input-and-the-environment)

## Files and directories

Whole files are read and written in one call. `File` reads and writes a part at a time, and closes
itself when it's no longer used.

```chimera
import std.fs

// The file closes when `file` goes away, as this function returns.
function printLines(path: string): void or fs.IoError
{
    var file := fs.open(path, .Read)
    mut var line := file.readLine()
    while (line != null)
    {
        print("- {line}")
        line = file.readLine()
    }
}

function main(): void or fs.IoError
{
    fs.createDirectory("notes")
    fs.write("notes/todo.txt", "buy milk\n")
    fs.append("notes/todo.txt", "call mum\n")
    print(fs.read("notes/todo.txt").trim().split("\n"))
    print("{fs.size("notes/todo.txt")} bytes")
    printLines("notes/todo.txt")
    print(fs.listDirectory("notes"))
    fs.deleteDirectory("notes", recursive: true)
    print(fs.exists("notes"))
}
```

```output
["buy milk", "call mum"]
18 bytes
- buy milk
- call mum
["todo.txt"]
false
```

Everything that can fail throws an `fs.IoError`: `NotFound`, `PermissionDenied`,
`AlreadyExists` or `Failed`. `readBytes` and `writeBytes` work with `u8[]` instead of text. An
open `File` keeps its file open, which on Windows stops the file and its folder from being
deleted, so keep it in a small scope, as `printLines` does.

## Paths

```chimera
import std.path

function main()
{
    var report := path.join("reports", "2026/summary.txt")
    print(report)
    print(path.fileName(report))
    print(path.stem(report))
    print(path.fileExtension(report))
    print(path.withExtension(report, "pdf"))
    print(path.parent(report) ?? "")
    print(path.normalize("a/./b/../c"))
}
```

```output
reports/2026/summary.txt
summary.txt
summary
txt
reports/2026/summary.pdf
reports/2026
a/c
```

Paths use `/`, which every `std.fs` function accepts on every system; on Windows, `\` and drive
letters work too.

## JSON

Structs and enums convert directly with `toJson()` and `fromJson(text)`:

```chimera
import std.json

struct Settings
{
    theme: string
    fontSize: int = 14
    recent: string[] = []
}

function main(): void or json.JsonError
{
    var settings := Settings(theme: "dark", recent: ["a.chi"])
    var text := settings.toJson()
    print(text)
    var loaded := Settings.fromJson("""{"theme": "light", "fontSize": 12, "recent": []}""")
    print(loaded.fontSize)
}
```

```output
{"theme":"dark","fontSize":14,"recent":["a.chi"]}
12
```

For JSON whose shape isn't known ahead of time, `json.parse` gives a `JsonValue` to look inside
with `switch`:

```chimera
import std.json

function describe(value: json.JsonValue): string => switch (value)
{
    .Null => "null"
    .Bool(flag) => "a bool, {flag}"
    .Number(number) => "a number, {number}"
    .Text(text) => "text, {text}"
    .Array(items) => "an array of {items.length}"
    .Object(fields) => "an object with {fields.keys}"
}

function main(): void or json.JsonError
{
    var value := json.parse("""{"name": "Ada", "tags": [1, 2]}""")
    print(describe(value))
    if (value is .Object(fields))
    {
        for ((key, field) in fields)
        {
            print("{key}: {describe(field)}")
        }
    }
}
```

```output
an object with ["name", "tags"]
name: text, Ada
tags: an array of 2
```

## CSV

```chimera
import std.csv

function main(): void or csv.CsvError
{
    var text := "name,city\nAda,London\n\"Hopper, Grace\",New York\n"
    for (row in csv.records(text))
    {
        print("{row["name"] ?? ""} lives in {row["city"] ?? ""}")
    }
    print(csv.format([["item", "price"], ["tea, green", "3"]]).trimEnd())
}
```

```output
Ada lives in London
Hopper, Grace lives in New York
item,price
"tea, green",3
```

`csv.parse` gives the rows as `string[][]`; `records` uses the first row as the keys. For large files, `csv.reader` gives
one row at a time, so only the rows you keep take memory:

```chimera
import std.csv

function main(): void or csv.CsvError
{
    var rows := csv.reader("item,price\ntea,3\ncake,5\n")
    rows.next()
    mut var total := 0
    while (true)
    {
        var row := rows.next()
        if (row == null)
        {
            break
        }
        total += int.parse(row[1]) ?? 0
    }
    print(total)
}
```

```output
8
```

## Command-line arguments

`std.args` handles flags, options and positional arguments, and writes `--help` for you:

```chimera
import std.args

function main(arguments: string[]): int
{
    var options := args.Parser(name: "resize", description: "Resizes images.")
        .flag("verbose", short: "v", help: "Say what's happening")
        .option("width", short: "w", help: "The new width", fallback: "800")
        .argument("files", help: "The images to resize", many: true)
        .parseOrExit(arguments)
    var width := options.integer("width") ?? 800
    for (file in options.argumentValues("files"))
    {
        if (options.flag("verbose"))
        {
            print("resizing {file} to {width} pixels")
        }
    }
    return 0
}
```

```powershell
chi run -- -v --width 640 cat.png dog.png
```

```text
resizing cat.png to 640 pixels
resizing dog.png to 640 pixels
```

`parseOrExit` prints the help for `-h` and `--help`, and a short message for a mistake; `parse`
throws an `args.ArgsError` instead, for you to handle.

## Running other programs

`process.run` runs a program, waits for it and gives back its output; `process.start` runs one
alongside yours, with pipes to talk to it while it runs.

```chimera
import std.process

function main(): void or process.ProcessError
{
    var result := process.run("git", ["--version"])
    if (result.succeeded)
    {
        print(result.output.trim())
    }

    var sorter := process.start("sort")
    for (word in ["pear", "apple", "fig"])
    {
        sorter.writeLine(word)
    }
    sorter.closeInput()
    mut var line := sorter.readLine()
    while (line != null)
    {
        print(line)
        line = sorter.readLine()
    }
    print("sort exited with {sorter.wait()}")
}
```

Programs are found the way a shell finds them. A program that doesn't exist throws
`ProcessError.NotFound`.

## HTTP requests

```chimera
import std.http

function main(): void or http.HttpError
{
    var page := http.get("https://example.com")
    print("{page.status}, {page.body.length} characters, {page.headers["content-type"] ?? "?"}")

    var created := http.post("https://httpbin.org/post", """{"name": "Ada"}""")
    print(created.ok)
}
```

HTTPS, redirects and compressed responses are handled for you. `http.request` takes any method,
headers, a timeout and a binary body. A response with an error status, such as 404, isn't an
error: check `status` or `ok`.

## An HTTP server

`http.listen` opens a server, and `serve` answers each request with what a handler returns,
serving every connection in a task of its own. This one starts on a free port, asks itself two
questions, and stops:

```chimera
import std.http
import std.net

struct Greeting
{
    greeting: string
}

function answer(request: http.Request): http.Response => switch (request.path)
{
    "/" => http.text("Hello from Chimera!")
    "/greet" => http.json(Greeting(greeting: "Hello, {request.query["name"] ?? "you"}!").toJson())
    _ => http.text("no such page", status: 404)
}

function run(server: http.Server)
{
    server.serve(answer)
}

function main(): void or http.HttpError or net.NetError
{
    var server := http.listen("127.0.0.1", 0)
    var serving := spawn run(server)
    var base := "http://127.0.0.1:{server.port}"
    print(http.get(base + "/").body)
    print(http.get(base + "/greet?name=Ada").body)
    print(http.get(base + "/missing").status)
    server.close()
    await serving
}
```

```output
Hello from Chimera!
{"greeting":"Hello, Ada!"}
404
```

Listen on `""` (every address) and a fixed port, such as `http.listen("", 8080)`, to serve for
real; [`examples/notes_server`](../examples/notes_server) is a complete JSON service.

## An HTTPS server

Give `http.listen` a certificate and its private key, and it serves HTTPS instead:

```chimera skip
var server := http.listen("", 443, certificate: "fullchain.pem", key: "privkey.pem")
server.serve(answer)
```

Both are PEM, as certificate authorities such as Let's Encrypt hand them out: the paths of the
files, as here, or the PEM text itself, such as one read from a secret store. The key can be
PKCS#8 (`BEGIN PRIVATE KEY`), or PKCS#1 (`BEGIN RSA PRIVATE KEY`) or SEC1 (`BEGIN EC PRIVATE
KEY`), but not protected by a password. A certificate that doesn't match its key, or a file that
isn't there, makes `listen` throw `NetError.Tls`. Each connection's TLS handshake runs in the
task that serves it, so a slow client doesn't hold up the others. TLS is Schannel's on Windows
and the system's OpenSSL 3 on Linux and macOS, as for clients. `net.listen` takes the same two
arguments for TLS over a plain `Connection`.

For a test on your own computer, `openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256
-nodes -keyout key.pem -out certificate.pem -days 365 -subj "/CN=localhost"` makes a certificate
that clients accept once they're told to trust it, or with `net.connect(..., tls: true, verify:
false)`.

## A SQLite database

`std.sqlite` keeps data in a SQLite database: a file, or `":memory:"` for one that lives in
memory. SQLite is part of every program that imports it, on every system, so there's nothing to
install:

```chimera
import std.json
import std.sqlite

struct Task
{
    id: int
    title: string
    done: bool
}

function main(): void or sqlite.SqliteError or json.JsonError
{
    var db := sqlite.open(":memory:")
    db.execute("CREATE TABLE tasks (id INTEGER PRIMARY KEY, title TEXT NOT NULL, done BOOLEAN NOT NULL DEFAULT 0)")
    db.execute("INSERT INTO tasks (title) VALUES (?)", ["Write the parser"])
    db.execute("INSERT INTO tasks (title, done) VALUES (?, ?)", ["Pick a logo", true])
    for (row in db.query("SELECT id, title, done FROM tasks WHERE done = ?", [false]))
    {
        print(Task.fromJson(row.json))
    }
    print(db.first("SELECT count(*) AS total FROM tasks")?.integer("total"))
}
```

```output
Task(id: 1, title: "Write the parser", done: false)
2
```

Values go in SQL as `?` and come as a list of ints, floats, strings, bools, or `sqlite.Value`
cases such as `.Null` and `.Blob(bytes)`, never pasted into the SQL text. `execute` gives the
number of rows it changed (and without parameters, runs a whole script, such as a schema),
`query` every row, and `first` the first row or `null`. A row reads its columns by name with
`integer`, `real`, `text`, `blob` and `boolean`, and `row.json` turns it into JSON, so
`Type.fromJson(row.json)` makes a struct of it; declare a column `BOOLEAN` for a `bool` field.
`db.lastInsertId` is the id of the row the last `INSERT` added.

`db.transaction(() => { ... })` keeps all of the work or, when it throws, none of it. A broken
constraint throws `SqliteError.Constraint`, SQL that doesn't compile `SqliteError.Failed`, and a
database another connection keeps locked for five seconds `SqliteError.Busy`. Tasks can share a
`Database`, and a query runs while the others keep going; give a transaction a connection of its
own. SQLite here has full-text search (FTS5) and math functions such as `sqrt`.

## TCP connections

A listener accepts connections; each is read and written as bytes or lines. A server usually
spawns a task per connection; this one echoes a single client in capitals:

```chimera
import std.net

function echo(listener: net.Listener): void or net.NetError
{
    var connection := listener.accept()
    mut var line := connection.readLine()
    while (line != null)
    {
        connection.writeLine(line.toUpper())
        line = connection.readLine()
    }
    connection.close()
}

function main(): void or net.NetError
{
    var listener := net.listen("127.0.0.1", 0)
    var server := spawn echo(listener)
    var client := net.connect("127.0.0.1", listener.port)
    client.writeLine("hello")
    print(client.readLine() ?? "")
    client.writeLine("chimera")
    print(client.readLine() ?? "")
    client.finishWriting()
    await server
    client.close()
}
```

```output
HELLO
CHIMERA
```

`net.connect(host, 443, tls: true)` makes an encrypted connection, checking the server's
certificate, as HTTPS does.

## UDP messages

UDP sends separate messages, with no connection:

```chimera
import std.net

function main(): void or net.NetError
{
    var receiver := net.udp("127.0.0.1")
    var sender := net.udp("127.0.0.1")
    sender.sendText("ping", "127.0.0.1", receiver.port)
    var message := receiver.receive()
    print("got {message.text}")
    receiver.sendText("pong", message.host, message.port)
    print("got {sender.receive().text}")
}
```

```output
got ping
got pong
```

## Regular expressions

Searches take time in proportion to the text, whatever the pattern. Raw strings hold patterns
without escapes:

```chimera
import std.regex

function main(): void or regex.RegexError
{
    var date := regex.compile("""(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})""")
    var text := "Released 2026-12-13, patched 2027-01-05."
    for (found in date.findAll(text))
    {
        print("{found.named("day") ?? ""}/{found.named("month") ?? ""}/{found.named("year") ?? ""}")
    }
    print(date.replace(text, """${day}.${month}.${year}"""))
    print(regex.compile("""\s*,\s*""").split("a , b,c"))
}
```

```output
13/12/2026
05/01/2027
Released 13.12.2026, patched 05.01.2027.
["a", "b", "c"]
```

## Hashes and encodings

```chimera
import std.encoding
import std.hash

function main()
{
    var data := "hello".bytes()
    print(encoding.hex(hash.sha256(data)))
    print(encoding.base64(data))
    print(string.fromUtf8(encoding.fromBase64("aGVsbG8=") ?? []) ?? "")
    var signature := hash.hmac(.Sha256, "secret".bytes(), data)
    print(encoding.hex(signature).length)
}
```

```output
2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824
aGVsbG8=
hello
64
```

`hash.equal` compares two digests in constant time, for checking secrets.

## Compression

```chimera
import std.compress

function main(): void or compress.CompressError
{
    var text := "chimera ".repeat(1000)
    var packed := compress.gzip(text.bytes())
    print("{text.length} characters, {packed.length < 100} that it's under 100 bytes")
    var unpacked := compress.fromGzip(packed)
    print(string.fromUtf8(unpacked) == text)
}
```

```output
8000 characters, true that it's under 100 bytes
true
```

`zlib`, `deflate` and their `from` functions work the same way. `compress.gzip(bytes, level: 9)` tries harder for smaller
data, and `level: 1` is the fastest. Decompressing stops at a limit (a gigabyte unless you pass one), so damaged or hostile
data can't fill your memory.

## Dates and times

```chimera
import std.time

function main()
{
    var moment := time.parseIso("2026-12-13T09:30:00Z")
    if (moment == null)
    {
        return
    }
    print(moment.format("EEEE, d MMMM yyyy 'at' HH:mm"))
    var later := moment.addingDays(20)
    print(later.iso)
    print("{time.daysInMonth(2028, 2)} days in February 2028")

    var watch := time.stopwatch()
    time.sleep(20)
    print("slept at least 20 ms: {watch.elapsed.milliseconds >= 20}")
}
```

```output
Sunday, 13 December 2026 at 09:30
2027-01-02T09:30:00Z
29 days in February 2028
slept at least 20 ms: true
```

`time.now()` is the current `Instant`; `.utc`, `.local` and `.at(offsetMinutes)` put it on the
calendar. `stopwatch()` times work on a clock that never jumps when the system clock is set.

## Random numbers

```chimera
import std.random

function main()
{
    mut var dice := random.Generator(seed: 7)
    var first := [dice.between(1, 6), dice.between(1, 6), dice.between(1, 6)]
    mut var again := random.Generator(seed: 7)
    var second := [again.between(1, 6), again.between(1, 6), again.between(1, 6)]
    print(first == second)

    var winner := random.pick(["Ada", "Grace", "Linus"]) ?? ""
    print(winner.length > 0)
}
```

```output
true
true
```

The module's functions (`between`, `below`, `fraction`, `chance`, `pick`, `shuffle`) use a
generator the system seeds, so each run differs; a `Generator` with a seed repeats the same
numbers, for tests and games.

## Input and the environment

```chimera
import std.env
import std.io

function main()
{
    print("running on {env.os}, in {env.currentDirectory}")
    var home := env.get("HOME") ?? env.get("USERPROFILE") ?? "an unknown home"
    print("home is {home}")
    print("What's your name?")
    var name := io.readLine() ?? "stranger"
    print("Hello, {name}!")
}
```

`io.readLine()` gives `null` at the end of input. `print` and `printError` need no import;
`io.write(text)` writes without a line break after it, and `io.writeBytes(bytes)` writes bytes.
