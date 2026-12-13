# Chimera documentation

Chimera is a compiled language with value types, reference counting instead of a garbage
collector, errors the compiler tracks for you, and tasks without `async`. It compiles to native
programs through LLVM and talks to C directly.

- **[Getting started](getting-started.md)**: install `chi`, write and run a first program, make a
  package, test it, and set up your editor.
- **The tour**, a chapter at a time:
  1. [Basics](tour/1-basics.md): variables, types, strings, functions and loops
  2. [Data](tour/2-data.md): structs, enums, optionals, lists, maps and tuples
  3. [Patterns](tour/3-patterns.md): `switch` and the patterns it matches
  4. [Functions, interfaces and generics](tour/4-functions.md): lambdas, interfaces, extensions and generic code
  5. [Errors and cleanup](tour/5-errors.md): throwing, catching, `finally` and `defer`
  6. [Classes and memory](tour/6-classes.md): reference types, destructors, `weak` and leaks
  7. [Concurrency](tour/7-concurrency.md): tasks, channels and shared state
  8. [Packages and tools](tour/8-packages.md): modules, dependencies, tests and `chi`'s commands
  9. [Talking to C](tour/9-c.md): calling C libraries, and letting them call back
- **[Recipes](recipes.md)**: the standard library by task: files, JSON, HTTP, processes,
  sockets, text and more.
- **[API reference](api/index.md)**: every standard-library module, and the
  [built-in types](api/builtins.md).

The [specification](../chimera-spec.md) is the complete, precise description of the language,
for when you need the exact rules.
