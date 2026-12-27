# The compiler in Chimera

Chimera's compiler, rewritten in Chimera: the `chi` that `scripts/install.ps1` installs and that every
release since 0.7.0 has. It builds programs, itself included, into the same machine code as the first
one, in C# in [`compiler`](../compiler), which the tests compare it with.

It's two packages. This folder has the compiler up to LLVM's code, which needs nothing but Chimera.
[`chi`](chi) has the `chi` command, which links LLVM's C library to make machine code.

| Part | C# | Here |
| --- | --- | --- |
| Tokens | `Lexer.cs` | [`lexer.chi`](src/lexer.chi) |
| Syntax tree | `Syntax.cs`, `Parser.cs` | [`syntax.chi`](src/syntax.chi), [`parser.chi`](src/parser.chi) |
| Formatter | `Formatter.cs` | [`formatter.chi`](src/formatter.chi), [`wrapping.chi`](src/wrapping.chi) |
| Declarations: imports, types, fields, members, signatures, interfaces | `Binder*.cs` | [`binder.chi`](src/binder.chi), [`names.chi`](src/names.chi), [`declarations.chi`](src/declarations.chi), [`signatures.chi`](src/signatures.chi), [`types.chi`](src/types.chi), [`symbols.chi`](src/symbols.chi) |
| Function bodies: a typed tree of what each does | `Binder*.cs`, `ConstantEvaluator.cs` | [`bodies.chi`](src/bodies.chi), [`statements.chi`](src/statements.chi), [`expressions.chi`](src/expressions.chi), [`calls.chi`](src/calls.chi), [`builtins.chi`](src/builtins.chi), [`patterns.chi`](src/patterns.chi), [`places.chi`](src/places.chi), [`conversions.chi`](src/conversions.chi), [`constants.chi`](src/constants.chi), [`bound.chi`](src/bound.chi) |
| Checks of the whole program: what functions throw, `mut` access, tasks, `main`, warnings | `Binder.Errors.cs`, `Binder.FunctionValues.cs`, `Binder.MutAccess.cs`, `Binder.Tasks.cs`, `Binder.Concurrency.cs`, `Binder.Warnings.cs` | [`checks.chi`](src/checks.chi), [`errors.chi`](src/errors.chi), [`stored.chi`](src/stored.chi), [`access.chi`](src/access.chi), [`tasks.chi`](src/tasks.chi), [`concurrency.chi`](src/concurrency.chi) |
| Copies of generic functions for the types they're used with | `Binder.Generics.cs` | [`generics.chi`](src/generics.chi) |
| What functions and interface values take into tasks, checked on those copies | `Binder.Sending.cs` | [`sending.chi`](src/sending.chi) |
| LLVM code | `NativeEmitter*.cs`, `CAbi.cs` | [`llvm`](src/llvm), where [`emitter.chi`](src/llvm/emitter.chi) says what each file does |
| Packages, their manifests and git dependencies | `Packages.cs`, `GitPackages.cs`, the Tomlyn library | [`packages.chi`](src/packages.chi), [`gitpackages.chi`](src/gitpackages.chi), [`toml.chi`](src/toml.chi) |
| One piece of LLVM code per module, for debug builds | `IrPartitioner.cs` | [`splitting.chi`](src/llvm/splitting.chi) |
| Units that LLVM optimizes on their own, for release builds | `IrUnits.cs` | [`units.chi`](src/llvm/units.chi) |
| Machine code | `LlvmBackend.cs` | [`backend.chi`](chi/src/backend.chi), [`compiling.chi`](chi/src/compiling.chi) |
| Linking, and finding the tools for it | `Chimera.Cli`, `Toolchain.cs` | [`linking.chi`](chi/src/linking.chi), [`toolchain.chi`](chi/src/toolchain.chi) |
| The `chi` command | `Chimera.Cli` | [`main.chi`](chi/src/main.chi), [`projects.chi`](chi/src/projects.chi), [`testing.chi`](chi/src/testing.chi), [`doctor.chi`](chi/src/doctor.chi), [`reporting.chi`](chi/src/reporting.chi) |
| `chi doc` | `Documentation.cs` | [`documentation.chi`](src/documentation.chi) |
| `chi lsp`: what names refer to, and the server | `SemanticModel.cs`, `LanguageServer.cs` | [`model.chi`](src/model.chi), [`server.chi`](chi/src/server.chi), [`watching.chi`](chi/src/watching.chi), [`protocol.chi`](chi/src/protocol.chi) |

`SelfHostTests` builds it and gives both compilers the same sources: every `.chi` file in this
repository, damaged and untidy copies of them and generated programs. Tokens, trees, formatted text
and errors must be the same, down to each error's place and help. To try it, list some files in a
text file:

```powershell
chi run selfhost -- tree files.txt
chi run selfhost -- format files.txt
```

For declarations it compares what each compiler has found once it has read every signature: whole
programs with their modules, copies with names swapped around, and generated declarations, right and
wrong. Here each line of the file is one program, its modules written `name=path` with tabs between
them, and the folder of the standard library comes after:

```powershell
chi run selfhost -- signatures programs.txt std
```

`bodies` in place of `signatures` goes on to what functions do. Every node of their typed trees must be
the same, with its type and place, and so must every error in them. Besides the repository's sources,
the test has a program with every kind of statement and expression, a mistake for nearly every error
the binder finds in bodies, and copies of all of these with names, operators and literals swapped.
`checks` goes further still, to the checks that need the whole program, and compares the errors that
each function can throw and every warning. Those checks stop at the first error, so the test has a
small program for each.

`copies` then makes the copies of generic functions, and compares each copy's typed tree and which
functions run when a type is stored as an interface. The test adds programs with generic code that's
used with many types.

`debug` and `release` write the LLVM code of each program, and `tests` that of a program that runs its
tests. The text must be the same as the C# compiler's, down to the last character. The test does this for
the calling conventions of Windows, Linux, macOS on ARM64 and WebAssembly:

```powershell
chi run selfhost -- release programs.txt std linux-x64
```

`modules` writes the pieces that a debug build compiles on their own, `units` those of a release build,
made small so that small programs have several, and `packages` what each package in a list of folders
is made of.

## The `chi` command

[`scripts/build-chi.ps1`](../scripts/build-chi.ps1) builds it, and
[`scripts/install.ps1`](../scripts/install.ps1) installs it. It takes a `chi` to build one: a release that
[`scripts/fetch-chi.ps1`](../scripts/fetch-chi.ps1) downloads builds the first, which is the new compiler
made by the old one. The first builds the second, and the second builds the third. Both of those are made
by the new compiler, so they must be the same.

So the source here can only use what that release has, of the language and of the standard library. A
change to the language comes in two steps: a release that has it, and then source that uses it, once
`fetch-chi.ps1` names that release.

To build it by hand while working on it,
first make what linking LLVM's C library needs in `chi/llvm`, with `link-llvm.ps1` on Windows or
`link-llvm.sh` elsewhere:

```powershell
./selfhost/chi/link-llvm.ps1
chi build selfhost/chi --release -o build/selfhost/chi.exe
```

The program loads LLVM 20's library when it starts, so put it next to the program as `LLVM-C.dll`,
`libLLVM-C.so` or `libLLVM-C.dylib`; on Windows, a folder on `PATH` does as well. Unless the runtime and
the standard library are there too, set `CHIMERA_RUNTIME_LIBRARY` and `CHIMERA_STD`. `chi doctor` shows
what it found.

`SelfHostCommandTests` runs both commands on two copies of the same folder. They must print the same,
exit with the same code and make the same files: objects, programs for other systems, lock files,
formatted sources, documentation. `SelfHostLanguageServerTests` gives both language servers the same
programs, whole, broken and half typed, and asks them the same questions. What's different:

- `chi add` keeps the comments and layout of `chimera.toml`; the C# one writes the file again.
- "Go to definition" opens the standard library's own files. The C# one, which has the library inside
  it, opens copies.
- A mistake in the compiler that a `catch` can't stop, such as an index out of range, would end the
  language server, so `chi lsp` runs it as a process of its own and starts another when it ends.
- What tells `chi` that a program doesn't need linking again is the hash of its files, not their times.

Types and symbols are kept in tables and refer to each other by number, not by reference: they form
cycles, which reference counting would never free.
