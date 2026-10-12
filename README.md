# Chimera

Chimera compiles `.chi` source to native machine code through LLVM. Read the complete
[language specification](chimera-spec.md) before changing the language.

This repository currently implements **M0: build and test foundation**. The bootstrap
compiler uses C# on .NET 10 and LLVMSharp.Interop 20.1.2 with the LLVM 20 C API. The
runtime is C11. LLVM's major version is checked before code generation; Windows
uses LLVM 20.1.8 and verifies downloaded archives against the official release's
SHA-256 digest. Linux and macOS install the LLVM 20 packages, allowing patch updates
within that major version.

The M0 subset accepts one `function main()` (optionally returning `void` or `int`),
literal `print`, `printError` and `panic` calls, and literal exit codes. It supports
UTF-8, LF/CRLF, nested comments, escaped strings, signed 64-bit integers, digit
separators, hexadecimal/binary/octal literals, and booleans. Recognized features
beyond this subset report CHI0098; lexer and parser errors report CHI0099. Variables,
user functions, interpolation, packages and Chimera `test` blocks are future work.
This is not yet a complete implementation of the specification.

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
and uses that published compiler to compile and run Hello, world! It writes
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
the host platform. The CLI's source-file argument and `-o` are bootstrap tooling;
manifest-based commands from section 22 will arrive in later milestones.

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

`tests/run` holds exact stdout/stderr/exit-code fixtures. `hello.chi` is Appendix B.1;
`tests/compile-fail/top_level` is Appendix B.9.5 with its exact diagnostic.
Unit tests also check the lexer/parser and deterministic malformed-input samples.
As features land, add the corresponding specification examples and diagnostics
to these suites, following section 23.9.
