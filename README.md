# Chimera

Chimera compiles `.chi` source to native machine code through LLVM. Read the complete
[language specification](chimera-spec.md) before changing the language.

The compiler implements variables, user functions, string interpolation, modules,
local path packages, and Chimera `test` blocks. It uses C# on .NET 10,
LLVMSharp.Interop 20.1.2 and the LLVM 20 C API. The
runtime is C11. LLVM's major version is checked before code generation; Windows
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
- `if`, loops, structs with automatic constructors, associated-value enums,
  exhaustive `switch`, optionals, and concrete error types with inferred or explicit
  contracts, `try`/`catch`/`finally`, and `?? throw`.
- Module aliases and selective imports, exported declarations, `chimera.toml`
  packages with local path dependencies, and executable or library builds.
- `test` blocks, `assert`, `assertEqual`, and `assertThrows`; tests run in fresh
  native processes, with filtering and failures isolated from later tests.

This remains a partial implementation of the full specification. Classes,
user-defined interfaces/methods, generics, maps/sets/fixed arrays, `is` patterns,
`with`, JSON, concurrency, low-level C interop, `std.*` modules, formatting and
documentation commands are future work. Unsupported features are diagnosed;
CHI0098 identifies recognized features that have not been implemented.

LLVM generates and optimizes native machine code. The C11 runtime provides
allocation, reference counting, collection operations, UTF-8 I/O, errors and traps,
as proposed in section 23.7. Clang links it statically into the executable. A compiled
Chimera program needs neither LLVM nor .NET installed. Debug builds include source
line information; Release builds optimize LLVM IR with the O2 pipeline.

## Build and test

Install a .NET 10 SDK, CMake 3.24 or newer, Ninja, LLVM 20 (including its shared C API
library and Clang, plus LLD on Windows), and your platform's C SDK. On Windows, install Visual Studio 2022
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

On Linux, install `clang-20`, `llvm-20`, `libllvm20` and `ninja-build` from
[apt.llvm.org](https://apt.llvm.org/). On macOS, use `brew install llvm@20 ninja`.
Set these variables to your installed files before invoking `scripts/build.ps1`:

| Variable | Meaning |
| --- | --- |
| `CHIMERA_LLVM_LIBRARY` | Full path to `LLVM-C.dll`, LLVM 20's `.so`, or `libLLVM.dylib` |
| `CHIMERA_CLANG` | Full path to the LLVM 20 `clang` executable |
| `CHIMERA_RUNTIME_LIBRARY` | Optional override for the built C runtime archive |

The build script compiles and tests the C runtime, restores locked NuGet packages,
builds the compiler with warnings treated as errors, and runs every xUnit test.
There are no optional skips for a missing LLVM installation. `-Publish` also builds
a compiler with a self-contained .NET runtime, includes the C runtime archive,
and uses that published compiler to run Hello, world!, a local package, and its
Chimera tests. It writes
`artifacts/chi-<RID>.tar.gz`. LLVM, Clang and the platform C SDK are external
prerequisites for the published compiler.

For example, after building on Windows:

```powershell
$env:CHIMERA_RUNTIME_LIBRARY = "$PWD/build/Debug/lib/chimera_runtime.lib"
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll check tests/run/hello.chi
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll run tests/run/hello.chi
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll build tests/run/hello.chi --emit-object --target linux-arm64 -o build/hello.o
```

`--target` currently supports object emission. Executable linking and execution use
the host platform. `CHIMERA_AR` can override `llvm-ar` for library archive builds.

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
compiled from source. Git and registry dependencies are not implemented.

Try the [local package example](examples/local-packages/application/src/main.chi):

```powershell
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll run examples/local-packages/application -- "Ada"
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll test examples/local-packages/application
dotnet compiler/Chimera.Cli/bin/Debug/net10.0/chi.dll test examples/local-packages/application --filter "copies"
```

`chi run -- args...` forwards arguments to `main(args: string[])`, including Unicode
arguments on Windows. Ordinary builds exclude test bodies from type checking and
code generation. Tests can use private declarations in their module, start with fresh
globals, and run in declaration order within each module; module files are ordered by
path. Dependency tests do not run as part of the application's tests. The runner prints
`PASS`/`FAIL` and totals, and exits with 1 if any test fails. Each test has a 60-second
timeout, configurable with `--timeout seconds`; captured output is shown for failures.

## Continuous integration

[The GitHub Actions workflow](.github/workflows/ci.yml) runs on pushes, pull requests
and manual dispatch. Each platform runs both Debug and Release builds:

| Platform | Architecture | Native runner | .NET RID |
| --- | --- | --- | --- |
| Windows | x64 | `windows-2022` | `win-x64` |
| Windows | ARM64 | `windows-11-arm` | `win-arm64` |
| Linux | x64 | `ubuntu-24.04` | `linux-x64` |
| Linux | ARM64 | `ubuntu-24.04-arm` | `linux-arm64` |
| macOS | x64 | `macos-15-intel` | `osx-x64` |
| macOS | ARM64 | `macos-15` | `osx-arm64` |

These are [GitHub's standard native runners](https://docs.github.com/en/actions/reference/runners/github-hosted-runners).
Tests check the compiler process's architecture against the matrix RID, emit and
inspect COFF/ELF/Mach-O objects for all six targets, then link and execute programs
on the native host. Release jobs test and upload the published compiler; every job
uploads test reports, including failures.

`tests/run` holds exact stdout/stderr/exit-code fixtures, including Appendices B.1,
B.2, B.3 and B.5. `tests/compile-fail` includes B.9.1–B.9.5 with exact diagnostics.
Tests also cover scopes and type rules, malformed input, local dependency graphs,
module cycles and visibility, Unicode arguments, closure snapshots, defaults and
evaluation order, errors/finally, test isolation, filters and timeouts. Runtime tests
check reference counting, copy-on-write and Unicode; test builds also check that
native programs release their owned objects at normal exit.

Unicode casing tables are pinned to Unicode 15.0.0 and checked in, so building needs
no Unicode download or Python. See [the generator](scripts/generate-unicode.py) and
[Unicode license](runtime/UNICODE-LICENSE.txt) when regenerating them.
