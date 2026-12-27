# The compiler

Chimera's compiler, written in Chimera: the `chi` that `scripts/install.ps1` installs and that every
release since 0.7.0 has. The first one was written in C#, and this one made the same machine code as it
for every program in this repository before that was removed.

It's two packages. This folder has the compiler up to LLVM's code, which needs nothing but Chimera.
[`chi`](chi) has the `chi` command, which links LLVM's C library to make machine code.

| Part | Where |
| --- | --- |
| Tokens | [`lexer.chi`](src/lexer.chi) |
| Syntax tree | [`syntax.chi`](src/syntax.chi), [`parser.chi`](src/parser.chi) |
| Formatter | [`formatter.chi`](src/formatter.chi), [`wrapping.chi`](src/wrapping.chi) |
| Declarations: imports, types, fields, members, signatures, interfaces | [`binder.chi`](src/binder.chi), [`names.chi`](src/names.chi), [`declarations.chi`](src/declarations.chi), [`signatures.chi`](src/signatures.chi), [`types.chi`](src/types.chi), [`symbols.chi`](src/symbols.chi) |
| Function bodies: a typed tree of what each does | [`bodies.chi`](src/bodies.chi), [`statements.chi`](src/statements.chi), [`expressions.chi`](src/expressions.chi), [`calls.chi`](src/calls.chi), [`builtins.chi`](src/builtins.chi), [`patterns.chi`](src/patterns.chi), [`places.chi`](src/places.chi), [`conversions.chi`](src/conversions.chi), [`constants.chi`](src/constants.chi), [`bound.chi`](src/bound.chi) |
| Checks of the whole program: what functions throw, `mut` access, tasks, `main`, warnings | [`checks.chi`](src/checks.chi), [`errors.chi`](src/errors.chi), [`stored.chi`](src/stored.chi), [`access.chi`](src/access.chi), [`tasks.chi`](src/tasks.chi), [`concurrency.chi`](src/concurrency.chi) |
| Copies of generic functions for the types they're used with | [`generics.chi`](src/generics.chi) |
| What functions and interface values take into tasks, checked on those copies | [`sending.chi`](src/sending.chi) |
| LLVM code | [`llvm`](src/llvm), where [`emitter.chi`](src/llvm/emitter.chi) says what each file does |
| Packages, their manifests and git dependencies | [`packages.chi`](src/packages.chi), [`gitpackages.chi`](src/gitpackages.chi), [`toml.chi`](src/toml.chi) |
| One piece of LLVM code per module, for debug builds | [`splitting.chi`](src/llvm/splitting.chi) |
| Units that LLVM optimizes on their own, for release builds | [`units.chi`](src/llvm/units.chi) |
| Machine code | [`backend.chi`](chi/src/backend.chi), [`compiling.chi`](chi/src/compiling.chi) |
| Linking, and finding the tools for it | [`linking.chi`](chi/src/linking.chi), [`toolchain.chi`](chi/src/toolchain.chi) |
| The `chi` command | [`main.chi`](chi/src/main.chi), [`projects.chi`](chi/src/projects.chi), [`testing.chi`](chi/src/testing.chi), [`doctor.chi`](chi/src/doctor.chi), [`reporting.chi`](chi/src/reporting.chi) |
| `chi doc` | [`documentation.chi`](src/documentation.chi) |
| `chi lsp`: what names refer to, and the server | [`model.chi`](src/model.chi), [`server.chi`](chi/src/server.chi), [`watching.chi`](chi/src/watching.chi), [`protocol.chi`](chi/src/protocol.chi) |

A program goes through these from top to bottom. Each module becomes a syntax tree on its own. Then the
binder finds out what every name means, first in declarations and then in function bodies, which gives
typed trees, and the checks of the whole program go over those. Generic functions are copied for the
types they're used with, and what's left becomes LLVM code.

- A mistake is thrown as an error, and caught where work can go on: at the next statement or
  declaration. So one mistake doesn't hide the others, and none is reported twice.
- Types and symbols are kept in tables and refer to each other by number, not by reference: they form
  cycles, which reference counting would never free.
- A mistake in the compiler that a `catch` can't stop, such as an index out of range, would end the
  language server, so `chi lsp` runs it as a process of its own and starts another when it ends.
- What tells `chi` that a program doesn't need compiling or linking again is the hash of its files, not
  their times.

[`tests/suite`](../tests/suite) tests it from the outside, as people use it, and
[`tests/rules/messages`](../tests/rules/messages) has a page for each part with the messages it gives and
programs that get them.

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

`CHIMERA_DUMP_IR=1` writes the LLVM code that it makes, and `CHIMERA_DUMP_IR=optimized` what LLVM makes of
that.
