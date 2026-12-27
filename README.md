# Chimera

Chimera compiles `.chi` source to native machine code through LLVM. Read the complete
[language specification](chimera-spec.md) before changing the language.

**Learning Chimera?** Start with the [documentation](docs/README.md): [getting
started](docs/getting-started.md), a [tour of the language](docs/tour/1-basics.md) in nine
chapters, [recipes](docs/recipes.md) for common jobs, and the [API reference](docs/api/index.md)
of the standard library. Every example in them is compiled and run by the test suite.

The compiler implements the language described in the specification, from variables
and functions through structs, enums, interfaces, generics, classes, errors and
concurrency, plus modules, local packages, the `std` library and the `chi` tools.
It's written in Chimera itself, in [`selfhost/`](selfhost), and uses the LLVM 20 C API. The
runtime is C11. Each `chi` is built by the last one released before it. The first compiler, in C#
on .NET 10 ([`compiler/`](compiler)), remains for the tests, which compare the two. LLVM's major version is checked before code generation; Windows
uses LLVM 20.1.8 and verifies downloaded archives against the official release's
SHA-256 digest. Linux and macOS install the LLVM 20 packages, allowing patch updates
within that major version.

Supported features include:

- Immutable `var` and mutable `mut var`, type inference, sized numbers, checked
  arithmetic, constant globals, tuples and destructuring, and lexical scopes.
- Typed functions, recursion, expression bodies, default and named arguments,
  `mut` parameters, local functions, and lambdas with immutable captured snapshots.
- UTF-8 strings, nested interpolation, escaped and raw strings, Unicode casing,
  built-in string/list/numeric methods, and value copies with copy-on-write lists.
- `if`, loops, labeled `break`/`continue`, structs and associated-value enums,
  exhaustive `switch` with guards, `or` patterns, range and tuple patterns,
  `is` patterns with narrowing, optionals, and `with` copies.
- Methods and `mut` methods, computed properties, static functions and variables,
  custom constructors, `private` members, enum members and raw values (`rawValue`,
  `fromRaw`), and generated `==`, hashing, `toString()`, `toJson()` and `fromJson()`.
- Interfaces with default members, interface values with dynamic dispatch, the
  built-in `Comparable`, `Equatable` and `Hashable`, and `extension`s that add members
  or interfaces to any type, including built-in types.
- Generic functions, structs, enums and classes, checked once against their
  constraints and specialized for each set of type arguments.
- `Map<K, V>` and `Set<T>` (insertion-ordered), fixed-size arrays `T[N]`.
- Classes with `mut` fields, `===`, `weak` references, `destructor`s and `shared class`.
- Concrete error types with inferred or explicit contracts, `try`/`catch`/`finally`,
  `?? throw`, and `capture` with `Outcome<T, E>`.
- `spawn`, `await` and `Task<T>` with structured waiting, failed-task propagation,
  protected top-level `mut var`s, `lock`, and deadlock detection.
- `unsafe` blocks, pointers, `@extern("C")` and `@extern("C", "Symbol")`,
  `@export("name")`, `@packed`, `@layout("C")` structs passed to and from C by value
  with each platform's calling convention, Chimera functions passed to C as callbacks,
  `sizeOf`/`alignOf` and `cString`.
- Module aliases and selective imports, exported declarations, `chimera.toml`
  packages with local path dependencies and C libraries (`[native]`), and executable
  or library builds.
- `test` blocks, `assert`, `assertEqual`, and `assertThrows`; tests run in fresh
  native processes, with filtering and failures isolated from later tests.
- `for` loops over your own types through `Iterator<T>`, `never` for functions that don't
  return, `private` members visible to their whole module, one-line raw strings
  (`"""\d{4}"""`), block-bodied computed properties, and `char.code` / `char.fromCode`.
- Every error in a program reported in one run, without follow-on errors from names
  whose declarations failed.
- `chi fmt` (canonical style, `--check` for CI), `chi doc` (Markdown from `///`) and
  `chi lsp`, a language server, with a [VS Code extension](editors/vscode).

The standard library lives in [`std/`](std) as Chimera source that comes with the compiler,
on top of C runtime functions:

| Module | What it does |
|---|---|
| `std.fs` | text and binary files (`read`, `write`, `readBytes`, `writeBytes`, `File`), directories, `rename`, `copy`, `size` |
| `std.path` | `join`, `fileName`, `stem`, `fileExtension`, `parent`, `normalize`, `absolute`, `relative`, with Windows drives and shares |
| `std.io` | `readLine` from standard input |
| `std.time` | `now`, `sleep`, `stopwatch`, `Instant`, `Duration`, and calendar dates: `DateTime` in UTC, local time or any offset, ISO 8601 with `iso` and `parseIso`, `format(pattern)`, adding days and months |
| `std.env` | `get`, `programPath`, `currentDirectory`, `os` |
| `std.process` | `run` (a program's output, with input and a working directory), `start` (a running program with pipes to talk to it while it runs) and `exit` |
| `std.http` | `get`, `post` and `request` over HTTP and HTTPS, with text or binary bodies, through WinHTTP on Windows and the system's libcurl on Linux and macOS; and an HTTP/1.1 server, `listen` and `serve`, with a task per connection, which serves HTTPS given a certificate and key |
| `std.net` | TCP: `connect` (optionally over TLS, with certificate checks), `listen` (optionally as a TLS server, with a certificate and key), `accept`, and connections that read and write bytes or lines while other tasks run; UDP sockets with `udp` |
| `std.sqlite` | SQLite databases, with SQLite 3.55 built in: `open`, `execute`, `query` and `first` with `?` parameters, rows that become structs through `row.json`, transactions, and connections shared by tasks |
| `std.json` | `JsonValue`, `parse`, `format`, `JsonError` |
| `std.compress` | gzip, zlib and raw deflate, both ways |
| `std.csv` | RFC 4180 `parse`, `records` keyed by the header row, `format` and `formatRecords` |
| `std.regex` | linear-time regular expressions: `find`, `findAll`, named groups, `replace`, `split` |
| `std.hash` | MD5, SHA-1, SHA-256, SHA-512, HMAC, CRC-32 and FNV-1a |
| `std.encoding` | hexadecimal and base64 (standard and URL-safe) |
| `std.args` | command-line flags, options and arguments, with generated `--help` |
| `std.random` | `between`, `below`, `fraction`, `chance`, `pick`, `shuffle`, and a seeded `Generator` |
| `std.math`, `std.sync` | math functions; `Channel<T>` |
| `std.c` | C's types sized for the target (`c.long`, `c.size`, `c.wchar`), the C standard library's common functions, `c.stringAt` to read C strings |

Lists join with `+`, `+=` and `append`, and case patterns can end with `..` to skip the
remaining fields. `defer` runs cleanup when the block ends, however it ends, last deferred
first: `var scene := load(level)` then `defer scene.unload()`. Strings have `padStart` and `padEnd` and read bytes with `string.fromUtf8`, floats
`format(decimals:)`, integers `format(radix:)`, and lists `slice(from:, to:)` as well as
`list[a..<b]`. Calls can write type arguments: `make<string>()`, `sync.Channel<int>()`.
`Outcome` is always available. C declarations take `T*?` for a pointer that may be null. Appendix D of the specification
records the decisions this implementation made where the specification left a choice.

Tasks run one at a time on their own operating-system threads: a task hands the
runtime's baton to another only when it waits (`await`, a lock, `sleep`, I/O), so
programs behave as they would on a single thread, each statement is one step, and
reference counts need no atomic operations.

LLVM generates and optimizes native machine code. The C11 runtime provides
allocation, reference counting, collection operations, UTF-8 I/O, errors and traps,
as proposed in section 23.7. Clang links it statically into the executable. A compiled
Chimera program needs neither LLVM nor .NET installed. Debug builds include source
line information; Release builds optimize LLVM IR with the O2 pipeline.

## Installing chi

Install a release, which needs no .NET SDK, CMake or LLVM. On Windows, in PowerShell:

```powershell
irm https://github.com/GabrielBigardi/chimera/releases/latest/download/install.ps1 | iex
```

On Linux, or macOS on Apple silicon:

```sh
curl -fsSL https://github.com/GabrielBigardi/chimera/releases/latest/download/install.sh | sh
```

Each puts `chi` in `~/.chimera/bin`, adds it to `PATH`, and checks that it can build a
program. `chi` brings the LLVM it generates code with; linking needs a C toolchain from the
system: on Windows, Visual Studio or its Build Tools with the C++ workload (the release
includes clang and lld, which use Microsoft's C runtime and the Windows SDK from there);
on Linux, `clang` from the distribution (`sudo apt-get install clang`); on macOS, the
Xcode command-line tools (`xcode-select --install`). `chi doctor` says what's missing.
On macOS, `chi` needs a Mac with Apple silicon; Intel Macs aren't supported. Set
`CHIMERA_VERSION` (such as `0.4.0`) to install a release other than the latest. Each release
also has the VS Code extension's `.vsix` and `SHA256SUMS`, which the installers check
downloads against.

### From this repository

With the prerequisites below in place, install `chi` from this repository:

```powershell
./scripts/install.ps1
```

This `chi` is the compiler written in Chimera ([`selfhost/`](selfhost)). The script downloads a
released `chi` from GitHub to build it with, and then it builds itself, twice; those two must be the
same. The script also builds the runtime, puts both into `~/.chimera/bin` with the standard library and LLVM 20's
library, records where clang is in `~/.chimera/bin/toolchain.json`, checks that the
installed `chi` builds a program with no `CHIMERA_*` variables set, and adds
`~/.chimera/bin` to your user `PATH` on Windows (on Linux and macOS it prints the line
to add to your shell profile). Run it again after pulling changes; `-Prefix` installs
elsewhere, `-NoPath` leaves `PATH` alone, and `-Uninstall` removes it. On Windows, run
`./scripts/setup-llvm-windows.ps1` first if LLVM 20 isn't installed.

`chi doctor` shows where `chi` found clang, llvm-ar, LLVM, the runtime and the standard
library. It looks for clang in `CHIMERA_CLANG`, `toolchain.json`, its own folder, the
usual LLVM 20 install locations (`Program Files/LLVM`, Homebrew's `llvm@20`,
`/usr/lib/llvm-20`) and on `PATH`; for the runtime and the standard library in
`CHIMERA_RUNTIME_LIBRARY` and `CHIMERA_STD`, and then in its own folder. LLVM is loaded when
`chi` starts, as `LLVM-C.dll`, `libLLVM-C.so` or `libLLVM-C.dylib` from that folder.

## Building for other systems

`chi build --target` builds a program for another operating system or processor, from any
machine:

```powershell
chi build --target linux-x64
chi build --target win-x64
```

The first writes `build/linux-x64/<name>`, the second `build/win-x64/<name>.exe`. The targets
are `linux-x64`, `linux-arm64`, `win-x64`, `win-arm64` and `wasi-wasm`, for WebAssembly
([below](#webassembly)); for macOS, `--emit-object` builds an object file to link on a Mac.

Nothing from the target system is needed: no Visual Studio for Windows programs, no C
library for Linux ones. `chi` links with lld, LLVM's linker, and a *target kit*: the Chimera
runtime built for the target, the code every program starts at, and stand-ins for the system
libraries that hold only the names of their functions. Release packages carry every kit.
`./scripts/install.ps1` builds the kits its machine can, the Windows kits on Windows and the
Linux kit on Linux, and installs any other kit in `build/targets` too. On Windows with WSL,
build the Linux kit there with `bash scripts/build-target-kit.sh linux-x64`, then run
`install.ps1` again. `chi doctor` lists the kits it has. On Windows lld comes with `chi`; on
Linux, install it with `sudo apt-get install lld`.

Programs for Linux need glibc 2.35 or newer (Ubuntu 22.04, Debian 12, Fedora 36 and later),
and programs for Windows need Windows 10 or later. A Linux program built on Windows needs
`chmod +x` once it's copied over. A package's C libraries (`[native]`, plus the
`[native.linux]` or `[native.windows]` section of the target) must be built for the target.
`--target` for the machine's own system uses its kit as well, so it works without Visual
Studio on Windows.

### WebAssembly

`chi build --target wasi-wasm` writes `build/wasi-wasm/<name>.wasm`, a WebAssembly module for
WASI 0.1 that runs wherever WASI does: with [Wasmtime](https://wasmtime.dev), with Node, or in
a browser with a WASI shim. With Wasmtime, `--dir .` lets the program use the current folder:

```powershell
wasmtime --dir . build/wasi-wasm/hello.wasm
```

Node runs it with a few lines of JavaScript, saved as `run.mjs` and run as
`node run.mjs build/wasi-wasm/hello.wasm`:

```js
import { readFile } from 'node:fs/promises';
import { WASI } from 'node:wasi';

const [file, ...args] = process.argv.slice(2);
const wasi = new WASI({ version: 'preview1', args: [file, ...args], env: process.env, preopens: { '.': '.' } });
const module = await WebAssembly.compile(await readFile(file));
wasi.start(await WebAssembly.instantiate(module, wasi.getImportObject()));
```

Files in the folders the host shares, the environment, time, JSON, regular expressions and
SQLite work as on other systems. WASI 0.1 has no threads, sockets or processes, so:

- Tasks take turns on one thread. A spawned task waits until another task waits for something
  (`await`, a channel, the end of a scope), then runs to its end. Waits that only a task
  suspended beneath the waiting one could end, such as two tasks answering each other over
  channels, stop the program with a deadlock trap.
- `std.net`, `std.http` and `std.process` throw errors saying they aren't available.
- `env.programPath` is the name the host started the program with.
- `int` is still 64-bit, but `std.c`'s `size`, `long` and pointers are 32-bit, as in C for
  wasm32.

Node's WASI can't list folders on Windows (`fs.listDirectory`); Wasmtime can. The kit holds
[wasi-libc](https://github.com/WebAssembly/wasi-libc), WASI's C library, and LLVM's builtins for
wasm32; programs link them statically, so the `.wasm` file is all they need. Release packages
carry it, and `bash scripts/build-target-kit.sh wasi-wasm` builds it from wasi-libc's source,
which `scripts/fetch-wasi.sh` downloads.

## Build and test

Install CMake 3.24 or newer, Ninja, LLVM 20 (including its shared C API
library and Clang, plus LLD on Windows), and your platform's C SDK. The tests also need a .NET 10
SDK, since they compare `chi` with the first compiler, in C#; `scripts/install.ps1` doesn't. On Windows, install Visual Studio 2022
Build Tools with the C++ tools and Windows SDK matching the target architecture.
On macOS, install Xcode Command Line Tools. PowerShell 7 (`pwsh`) runs the build script
on all three operating systems.

On Windows, configure the pinned toolchain:

```powershell
./scripts/setup-llvm-windows.ps1 -Architecture x64
./scripts/build.ps1 -Configuration Debug -RuntimeIdentifier win-x64
./scripts/build.ps1 -Configuration Release -RuntimeIdentifier win-x64 -Publish
```

Use `arm64` and `win-arm64` on a native Windows ARM64 machine. Run the setup script
and build script in the same PowerShell session so the toolchain variables persist.
Setup reuses LLVM 20.1.8 from `Program Files/LLVM` or `PATH` when Clang, LLD and
the C API DLL match the requested architecture. Otherwise it uses the verified
repository cache or downloads the pinned archive with visible progress, a
three-minute limit per attempt and one retry. CI limits the setup step to ten minutes.
LLVM's own ARM64 release can't generate WebAssembly, so on ARM64 the scripts leave
`CHIMERA_LLVM_LIBRARY` unset and use the library that `scripts/fetch-llvm.ps1` downloads
instead, the one `chi`'s release packages have.

On Linux, install `clang-20`, `llvm-20`, `libllvm20` and `ninja-build` from
[apt.llvm.org](https://apt.llvm.org/). On macOS, use `brew install llvm@20 ninja`.
Set these variables to your installed files before invoking `scripts/build.ps1`:

| Variable | Meaning |
| --- | --- |
| `CHIMERA_LLVM_LIBRARY` | Full path to `LLVM-C.dll`, LLVM 20's `.so`, or `libLLVM.dylib` |
| `CHIMERA_CLANG` | Full path to the LLVM 20 `clang` executable |
| `CHIMERA_RUNTIME_LIBRARY` | Optional override for the built C runtime archive |

The build script compiles and tests the C runtime, restores locked NuGet packages,
builds the C# compiler with warnings treated as errors, and runs every xUnit test.
There are no optional skips for a missing LLVM installation. `-Publish` also builds
`chi`, the compiler in Chimera, with [`scripts/build-chi.ps1`](scripts/build-chi.ps1): a folder
with everything it needs besides Clang and the platform C SDK, and nothing of .NET. It uses
that `chi` to run Hello, world!, a local package, and its Chimera tests, and writes
`artifacts/chi-<RID>.tar.gz`. Except on Windows x64, which has LLVM's own release, LLVM's library
comes from the libLLVM package on nuget.org, which needs nothing else from the system.

There are two sets of tests while the C# compiler is still here. The newer one is written in
Chimera, in [`tests/suite`](tests/suite), and tries `chi` from the outside: it builds and runs
programs, checks what's said about their mistakes, links with target kits and C libraries, makes
HTTP requests and talks to the editor server. The rules of the language are programs in
[`tests/rules`](tests/rules), Markdown pages by topic, and by message, whose comments say what's wrong where. The build
script runs these tests too, and they can run by themselves once the runtime is built, with a `chi` made
from the sources first or with another one:

```powershell
./scripts/test.ps1
./scripts/test.ps1 -Configuration Debug -Filter server/
./scripts/test.ps1 -Chi build/new-chi/chi.exe
```

To try a change to the compiler, install it from this repository, or build it into a folder of its
own and run it from there:

```powershell
./scripts/build-chi.ps1 -Output build/new-chi -Runtime build/Release/lib/chimera_runtime.lib -Llvm $env:CHIMERA_LLVM_LIBRARY
./build/new-chi/chi run tests/run/hello.chi
./build/new-chi/chi build tests/run/hello.chi --target linux-arm64 -o build/hello
```

`--target` links with the kits in `CHIMERA_TARGETS`, when it's set, or in `targets` next to
`chi` ([Building for other systems](#building-for-other-systems)); `scripts/build-target-kit.ps1`
and `scripts/build-target-kit.sh` build them into `build/targets`. `CHIMERA_AR` can override
`llvm-ar` for library archive builds.
`CHIMERA_DUMP_IR=1` writes the generated LLVM IR, for debugging the compiler: beside the
output for `--emit-object`, and one file for each module in the output's `.chi-cache` folder
for other builds. `CHIMERA_DUMP_IR=optimized` writes what LLVM has made of it, beside each object.

Format and document a package with:

```powershell
chi fmt examples/local-packages/application
chi fmt examples/local-packages/application --check
chi doc examples/local-packages/greeter
```

`chi fmt` only reformats source that compiles, and it refuses to write a file whose
tokens would change. `chi doc` writes `build/doc/index.md` and one page per module.

## Examples

Each directory under [`examples/`](examples) is a package with doc comments and its own
`test` blocks. The test suite builds and runs every example, compares its output with
[`tests/examples`](tests/examples), runs its tests and checks that it is formatted.

| Example | What it shows |
| --- | --- |
| [`shapes`](examples/shapes) | interfaces with default members, interface values, generic functions, a generic `Stack<T>` and search tree, extensions, a checked constructor |
| [`calculator`](examples/calculator) | a tokenizer and recursive-descent parser, recursive enums, `switch` with guards and `or`, error contracts, `capture` with `Outcome` |
| [`tasks`](examples/tasks) | a multi-module task tracker: commands, structs copied with `with`, `Set`, stable sorting, saving and loading with `toJson`/`fromJson` and `std.fs` |
| [`word_count`](examples/word_count) | text statistics: maps, sets, constant sets, `reduce`, Unicode-aware strings, `main` returning an exit code |
| [`concurrency`](examples/concurrency) | `spawn`/`await`, a failed task caught at `await`, protected globals and `lock`, a `Channel` pipeline, a `shared class`, structured waiting |
| [`file_tree`](examples/file_tree) | classes as shared references, `weak` parent links, `===`, destructors that run at a predictable point, structs versus classes |
| [`checksums`](examples/checksums) | wrapping arithmetic and bit operations (FNV-1a, Adler-32, CRC-32), a fixed-size table, `@packed`, pointers and C functions in `unsafe` |
| [`bank`](examples/bank) | errors with explicit contracts, `try`/`catch`/`finally`, `?? throw`, `mut` parameters and transfers that roll back by changing a copy |
| [`notes_server`](examples/notes_server) | a JSON notes service: the `std.http` server with a task per connection, a `shared class` store, `toJson`/`fromJson`, `std.args` and one-line raw strings; without `--serve` it starts, sends itself requests and stops |
| [`quill`](examples/quill) | a static site generator, the largest example: a Markdown parser (nested lists, GitHub tables, code spans), syntax highlighting, navigation and link checking, and a preview server; `chi run -- serve docs` serves this repository's documentation |
| [`orb_catcher`](examples/orb_catcher) | a small game on raylib: a C library linked through `[native]`, `@layout("C")` structs passed by value, a safe binding module, `std.random`; its rules are tested without a window. It needs raylib in its `vendor` folder, so the test suite only checks and format-checks it |
| [`battle`](examples/battle) | a million soldiers in two armies, flowing along flow fields and fighting, at 60 frames a second: a structure of arrays, passes that are plain loops over lists, a counting sort for the cache, one instanced draw call fed straight from list memory, `@export` to ask for the faster GPU, and the same simulation in C to compare with. Like `orb_catcher`, it needs raylib in its `vendor` folder |
| [`local-packages`](examples/local-packages) | a package that depends on a local library package |

Run an example and its tests, from the repository root:

```powershell
chi run examples/calculator
chi run examples/calculator -- "2 ^ 10" "1 / 0"
chi test examples/calculator
```

## Performance

[`benchmarks/`](benchmarks) holds seven programs written in Chimera, C, Go and C#, and a script
that builds, times and compares them. Release builds of Chimera match C on floating-point and
integer loops over lists and structs, sort faster than all three, write and read JSON faster
than Go, build strings as fast as C, and make and drop objects faster than C's `malloc` and as
fast as Go's and C#'s garbage collectors. See [the results](benchmarks/README.md#results).

## C libraries

A package calls C functions declared with `@extern("C")` and names the libraries that
hold them in `chimera.toml`; every program that uses the package links them:

```toml
[native]
libraries = ["raylib"]
library-paths = ["vendor/raylib/lib"]

[native.windows]
libraries = ["opengl32", "gdi32", "winmm", "user32", "shell32"]
c-runtime = "dynamic"
```

`[native.windows]`, `[native.linux]` and `[native.macos]` add libraries for one
operating system; macOS can list `frameworks`, and Windows can choose
`subsystem = "windows"` for a program without a console and `c-runtime = "dynamic"`
for libraries built for the DLL C runtime (most prebuilt MSVC libraries). A shared library
from `library-paths` goes next to the program, which finds it there on every system.
`@layout("C")` structs cross C calls by value, following the C calling convention of
each supported platform. A function-typed parameter of an `@extern` function, such as
`compare: (u8*, u8*) => i32`, takes a Chimera function or a lambda without captures as
a C callback, so `qsort` or a library's event handlers can call back into Chimera;
[`tests/interop`](tests/interop/structs) checks structs and callbacks in both
directions on every CI target. See [`examples/orb_catcher`](examples/orb_catcher) for
a game built on raylib, and [`examples/battle`](examples/battle) for a million soldiers drawn
with raylib's lower-level rlgl in one instanced draw call.

## Editor support

`chi lsp` is a Language Server Protocol server on standard input and output. It reports
diagnostics as you type, shows types, signatures and `///` comments on hover, goes to
definitions (including into the standard library), finds references, renames names
across the package (refusing a rename that would break it), shows parameter hints while
you type a call, completes members, module members, names in scope and keywords, formats
documents and provides an outline.

[`editors/vscode`](editors/vscode) is a VS Code extension with highlighting, snippets (such
as `defer`) and a client for the server, and no dependencies. `editors/vscode/package.ps1` packages it as
`artifacts/chimera-<version>.vsix`; install that with
`code --install-extension artifacts/chimera-<version>.vsix`. The extension runs the `chi`
that `scripts/install.ps1` installed, or `chi` on `PATH`; the `chimera.server.command`
setting can name another command, such as `["C:/path/to/chi", "lsp"]`.
Other editors can run `chi lsp` for files with the `.chi` extension.

### Debugging

Debug builds (the default for `chi build` and `chi run`) describe every local variable and
parameter to debuggers, with Chimera's type names: structs, tuples, optionals, enums (by case
name), classes, arrays, and strings, lists and maps through small formatters. In VS Code, add a
launch configuration of type `chimera` (or press F5 in a Chimera file), set breakpoints in
`.chi` files, and debug: the extension builds the package with `chi build` and starts a native
debugger, the C/C++ extension's on Windows (with `editors/vscode/debug/chimera.natvis`) or
CodeLLDB or LLDB DAP anywhere (with `editors/vscode/debug/chimera_lldb.py`).

```json
{
  "type": "chimera",
  "request": "launch",
  "name": "Debug Chimera program",
  "program": "${workspaceFolder}",
  "args": []
}
```

Chimera frees memory by reference counting, so class instances that hold each other in a
cycle are never freed. Debug builds check for that when the program ends, and name the
cycles with where each object was created and the fields that hold it:

```text
leak report: 5 objects were never freed, because of a reference cycle:
  Node created at main.chi:30:19 in main
    .children holds Node created at main.chi:31:18 in main
    .parent holds the first Node
  kept alive by it: Label created at main.chi:34:20 in main
  and 2 values (strings, lists, maps, closures) that they hold
help: objects that hold each other are never freed; make one reference in each cycle `weak`, such as a child's reference to its parent (14.5)
note: debug builds report leaks when the program ends; CHIMERA_LEAK_REPORT=0 turns this off
```

`CHIMERA_LEAK_REPORT=0` turns the report off; release builds never make it.

From a terminal, `lldb ./program` followed by
`command script import editors/vscode/debug/chimera_lldb.py` gives the same views.

## Packages and Chimera tests

`chi new demo` creates `demo/chimera.toml` and `demo/src/main.chi`. In the package
directory, `chi check`, `chi build`, `chi run`, and `chi test` find the nearest
manifest. You can also pass a source file or a package directory explicitly.
A source file inside a package loads that package and its dependencies.
Packages without `main` build a static `.lib` or `.a` archive.

Each `src/**/*.chi` file is a module: `src/models/contact.chi` becomes
`models.contact`. Declarations are private to their module unless marked `export`.
Use `import models.contact as contacts` or `import { Contact } from models.contact`.
Modules may import each other; declarations are collected before bodies are checked.

Add a local dependency with `chi add greeter --path ../greeter`, or edit the manifest:

```toml
[package]
name = "demo"
version = "0.1.0"
edition = "2026"

[dependencies]
greeter = { path = "../greeter" }
```

Paths are relative to the manifest. `import greeter.messages` imports the dependency's
`src/messages.chi`; only its exported declarations are accessible. Dependencies are
compiled from source.

Debug builds compile each module, the standard library's included, to an object of its own,
in parallel, and keep the objects in `.chi-cache` beside the output (`build/.chi-cache`), named
by a hash of their code. A rebuild compiles only the modules whose code changed, and links only
if an object, the runtime or a library changed. Release builds do the same with a large program,
where each module also gets copies of the small functions it calls in others, so that they can
still be inlined; a small program is optimized as a whole. When no source, option or tool is
different from the last build, `chi build` and `chi run` don't even check the program again.
Deleting `.chi-cache` is always safe.

A package in a git repository works the same way:
`chi add json5 --git https://github.com/someone/json5-chi --tag v1.2.0` adds
`json5 = { git = "...", tag = "v1.2.0" }` (or use `branch`, `rev`, or nothing for the
default branch). The first build fetches it with `git` and records its exact commit in
`chimera.lock`, so builds stay the same until `chi update` moves to newer commits.
Commit `chimera.lock` with your application. Fetched packages are cached by commit in
`~/.chimera/packages`. There is no package registry yet.

Try the [local package example](examples/local-packages/application/src/main.chi):

```powershell
chi run examples/local-packages/application -- "Ada"
chi test examples/local-packages/application
chi test examples/local-packages/application --filter "copies"
```

`chi run -- args...` forwards arguments to `main(args: string[])`, including Unicode
arguments on Windows. Ordinary builds exclude test bodies from type checking and
code generation. Tests can use private declarations in their module, start with fresh
globals, and run in declaration order within each module; module files are ordered by
path. Dependency tests do not run as part of the application's tests. `chi test` builds one
program with every test, and runs each test in a process of its own. The runner prints
`PASS`/`FAIL` and totals, and exits with 1 if any test fails. Each test has a 60-second
timeout, configurable with `--timeout seconds`; captured output is shown for failures.

## Continuous integration

[The GitHub Actions workflow](.github/workflows/ci.yml) runs on pushes, pull requests
and manual dispatch. Each platform runs both Debug and Release builds:

| Platform | Architecture | Native runner | Target |
| --- | --- | --- | --- |
| Windows | x64 | `windows-2022` | `win-x64` |
| Windows | ARM64 | `windows-11-arm` | `win-arm64` |
| Linux | x64 | `ubuntu-24.04` | `linux-x64` |
| Linux | ARM64 | `ubuntu-24.04-arm` | `linux-arm64` |
| macOS | ARM64 | `macos-15` | `osx-arm64` |

These are [GitHub's standard native runners](https://docs.github.com/en/actions/reference/runners/github-hosted-runners).
On Windows and Linux the tests also run programs as WebAssembly, in Node, with a kit the workflow
builds first; `CHIMERA_REQUIRE_WASI=1` makes them fail instead of skipping those without it.
[The release workflow](.github/workflows/release.yml) runs when a tag such as `v0.4.0`
is pushed (it must match `Toolchain.Version`): on the same runners, except for Ubuntu
22.04 on Linux, it builds and tests a Release `chi`, packages it with
[`scripts/package-release.ps1`](scripts/package-release.ps1),
installs the package with [the release installer](scripts/release) and builds a program
with it, then drafts a GitHub release with the packages, the VS Code extension, the
installers and `SHA256SUMS`, with the notes in `.github/releases/<tag>.md`, for someone to
check and publish. Run by hand without a tag, it does everything but draft the release.
Tests check the compiler process's architecture against the matrix RID, emit and
inspect COFF/ELF/Mach-O objects for every target, then link and execute programs
on the native host. Release jobs test and upload the published compiler; every job
uploads test reports, including failures.

`tests/run` holds exact stdout/stderr/exit-code fixtures, including the tour (section 2,
also checked for its JSON files and test output) and Appendices B.1 to B.8, and runs
each program in its own directory. `tests/compile-fail` includes B.9.1–B.9.9 with exact
diagnostics; an `exitcode` file marks warning-only cases.
Tests also cover scopes and type rules, malformed input, local dependency graphs,
module cycles and visibility, Unicode arguments, closure snapshots, defaults and
evaluation order, errors/finally, test isolation, filters and timeouts, the
diagnostics of every new feature, the standard library, JSON round trips, and the
formatter (idempotent, and a no-op on every canonical test program). Runtime tests
check reference counting, copy-on-write and Unicode; test builds also check that
native programs release their owned objects at normal exit.

Unicode casing tables are pinned to Unicode 15.0.0 and checked in, so building needs
no Unicode download or Python. See [the generator](scripts/generate-unicode.py) and
[Unicode license](runtime/UNICODE-LICENSE.txt) when regenerating them.

## License

Chimera is under the [MIT License](LICENSE). Releases also include LLVM, under the Apache
License 2.0 with LLVM Exceptions (`LLVM-LICENSE.txt`), and Unicode data, under the
[Unicode License](runtime/UNICODE-LICENSE.txt).
