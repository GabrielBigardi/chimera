# The compiler in Chimera

Chimera's compiler, being rewritten in Chimera. The one that builds programs is still the C# one in
[`compiler`](../compiler), and stays the reference until this one can build itself.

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
| Machine code, linking, packages, the `chi` command | `LlvmBackend.cs`, `Packages.cs`, `Chimera.Cli` | not yet |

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

Types and symbols are kept in tables and refer to each other by number, not by reference: they form
cycles, which reference counting would never free.
