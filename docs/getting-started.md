# Getting started

## Install

On Windows, in PowerShell:

```powershell
irm https://github.com/GabrielBigardi/chimera/releases/latest/download/install.ps1 | iex
```

On Linux, or macOS on Apple silicon:

```sh
curl -fsSL https://github.com/GabrielBigardi/chimera/releases/latest/download/install.sh | sh
```

The installer puts `chi` in `~/.chimera/bin`, adds it to your `PATH`, and builds a program to
check that everything works. `chi` brings its own LLVM; linking needs the system's C toolchain:
Visual Studio or its Build Tools with the C++ workload on Windows, `clang` on Linux, and the
Xcode command-line tools on macOS. If something is missing, `chi doctor` says what and how to
get it. (To build `chi` from source instead, see the [README](../README.md#installing-chi).)

Open a new terminal and check:

```powershell
chi --version
```

## A first program

Save this as `hello.chi`:

```chimera
function main()
{
    var name := "world"
    print("Hello, {name}!")
}
```

and run it:

```powershell
chi run hello.chi
```

```output
Hello, world!
```

`chi run` compiles the program to a native executable and runs it. `{name}` inside a string puts
a value there. `var` declares a variable that can't change; `:=` lets the compiler work out its
type, here `string`.

## A package

Real programs are packages: a folder with a `chimera.toml` manifest and the code in `src/`.

```powershell
chi new greeter
cd greeter
```

That makes:

```text
greeter/
  chimera.toml
  src/
    main.chi
```

`chimera.toml` names the package and lists its dependencies:

```toml
[package]
name = "greeter"
version = "0.1.0"
edition = "2026"

[dependencies]
```

and `src/main.chi` holds a program and a test:

```chimera
function main()
{
    print("Hello, Chimera!")
}

test "arithmetic"
{
    assertEqual(1 + 1, 2)
}
```

```output
Hello, Chimera!
```

Inside the package, the commands need no file names:

```powershell
chi run
chi test
```

```text
Hello, Chimera!
PASS  arithmetic

1 passed, 0 failed
```

Let's make it greet whoever is named on the command line. `main` can take the arguments as a
`string[]`, and return an `int` to set the program's exit code:

```chimera
function main(arguments: string[]): int
{
    if (arguments.isEmpty)
    {
        printError("usage: greeter <name>...")
        return 1
    }
    for (name in arguments)
    {
        print("Hello, {name}!")
    }
    return 0
}
```

```powershell
chi run -- Ada Grace
```

```text
Hello, Ada!
Hello, Grace!
```

Everything after `--` goes to the program.

## The `chi` command

| Command | What it does |
|---|---|
| `chi run [-- arguments]` | builds the program and runs it |
| `chi build` | builds it into `build/`; `--release` makes an optimized build, `--target linux-x64` one for another system |
| `chi test [--filter text]` | runs the `test` blocks |
| `chi check` | finds errors, in tests too, without building anything |
| `chi fmt` | formats the code in Chimera's one style; `--check` only reports |
| `chi doc` | writes Markdown documentation from `///` comments |
| `chi add`, `chi update` | add and update dependencies ([Packages and tools](tour/8-packages.md)) |
| `chi doctor` | shows where `chi` finds clang, LLVM and its runtime |

Debug builds, the default, include what debuggers need, and report objects that were never
freed when the program ends ([Classes and memory](tour/6-classes.md)). Release builds are
optimized and leave both out.

Rebuilds are quick. A debug build compiles each module of your program, and each module of the
standard library it uses, on its own and in parallel, and keeps what it compiled in `.chi-cache`
beside the program. The next build compiles only the modules whose code changed, and if none
did, it doesn't link either. A release build optimizes the whole program at once, so any change
compiles all of it again, but one with no changes is reused too. You can delete `.chi-cache` at
any time. `chi test` builds one program with every test, and runs each test in a process of its
own.

`--target` builds for Linux or Windows, on x64 or ARM64 processors, from any machine:
`chi build --target win-x64` on Linux writes `build/win-x64/<name>.exe`, and
`chi build --target linux-arm64` on Windows writes `build/linux-arm64/<name>`. The targets are
`linux-x64`, `linux-arm64`, `win-x64`, `win-arm64` and `wasi-wasm`, which makes a WebAssembly
module, `build/wasi-wasm/<name>.wasm`, to run with Wasmtime, Node or a browser
([WebAssembly](../README.md#webassembly)); `chi doctor` lists those your `chi` can build for.

## Your editor

The VS Code extension highlights Chimera, shows errors as you type, explains things on hover,
goes to definitions, finds references, renames, completes, formats, and debugs with
breakpoints. Download `chimera-<version>.vsix` from the
[latest release](https://github.com/GabrielBigardi/chimera/releases/latest) and install it:

```powershell
code --install-extension chimera-0.4.1.vsix
```

It runs the `chi` that the installer put on your `PATH`. To debug, install the C/C++ extension
on Windows (or CodeLLDB anywhere), open a Chimera file, and press F5.

Other editors can run `chi lsp`, a language server, for files ending in `.chi`.

## Next

The [tour](tour/1-basics.md) goes through the language a chapter at a time.
