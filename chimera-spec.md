# Chimera: Language Specification and Implementation Guide

| | |
|---|---|
| Version | 0.1 (draft) |
| Date | October 2026 |
| Source file extension | `.chi` |
| Toolchain command | `chi` |
| Compiler backend | LLVM |

Chimera is a statically typed language that compiles to native machine code through LLVM. It combines C#'s structure with TypeScript's ease of use, and it is built around one idea: **nothing important is hidden**. A program starts at one visible `main`, and nothing runs before it. Everything that can change is marked with `mut`. Values never secretly share memory. The compiler always knows which errors can happen.

This document is the single source of truth for turning Chimera into a working language: the compiler, the runtime, the standard library and the tools. It is written for both humans and AI agents.

---

## How to use this document

### Status labels

Sections, and some individual rules, carry a status label:

- **[Decided]**: agreed with the language owner. Do not change it without the owner's explicit approval.
- **[Proposed]**: filled in by the specification author so the language is complete and implementable. Implement it exactly as written. If a proposed rule causes a real problem, record it in Appendix D and ask the owner instead of silently diverging.

A rule inherits its section's label unless it carries its own.

### Wording

"Must" is a hard requirement, "should" is a strong recommendation, and "may" is optional.

### Code blocks

- Blocks tagged `chimera` contain Chimera source code.
- Blocks tagged `text` contain exact program output or exact compiler diagnostics.
- Every complete program (one that contains a `main` function) followed by a `text` block of output is a golden test: it must compile, and running it must print exactly that output. Every `chimera` block followed by a diagnostic is a compile-fail test.
- `// ...` inside a code block marks code left out for brevity.

### Rules for everyone working on Chimera, including AI agents

1. **This document wins.** If the implementation and this document disagree, fix the implementation, or propose a change to the document and get it approved.
2. **Never change a [Decided] rule on your own**, even if another design looks better. Raise it with the owner.
3. **Never fill a gap silently.** If something isn't specified, add it to Appendix D with a suggested answer, and continue with the simplest behavior that fits the design principles (1.1).
4. **Keep every example working.** When a feature lands, its examples from this document go into the test suite with their exact expected output.
5. **Every diagnostic in 23.8 must exist**, with its code and a message that explains the problem and suggests a fix.
6. **Never add hidden behavior:** no code that runs before `main`, no implicit conversions that lose information, no truthiness, no fall-through, no implicit sharing of values.
7. **Write all Chimera code in the canonical style (22.4):** braces on their own lines, no semicolons, four-space indentation.

---

## Contents

1. Overview
2. A Tour of Chimera
3. Source Files and Lexical Structure
4. Program Structure
5. Variables
6. Types
7. Expressions and Operators
8. Statements and Control Flow
9. Patterns and `switch`
10. Functions and Lambdas
11. Structs
12. Enums
13. Interfaces and Extensions
14. Classes
15. Generics
16. Errors
17. Concurrency
18. Memory Model
19. Low-Level Programming and C Interop
20. Testing
21. Standard Library (Version 1 Outline)
22. Tooling and Formatting
23. Implementation Guide
- Appendix A. Grammar
- Appendix B. Example Programs
- Appendix C. Decision Log
- Appendix D. Open Questions

---

## 1. Overview

### 1.1 Design principles [Decided]

1. **Nothing hidden.** Execution starts at `main`, and nothing runs before it. Anything that can change is marked with `mut`. Values don't secretly share memory. The compiler knows every error a call can produce.
2. **Obvious over clever.** Full words instead of abbreviations (`function`, `impl`), one clear way to write common things, no truthiness, no implicit conversions that lose data.
3. **Familiar to C# and TypeScript developers.** Braces, `switch` expressions, `try`/`catch`, `interface`, `enum`, `struct`, `=>` lambdas, `?.` and `??`, object literals.
4. **Safe by default.** No null crashes, exhaustive `switch`, checked arithmetic, bounds-checked indexing, no data races on shared variables.
5. **Native and predictable.** Compiled through LLVM to machine code. No garbage collector, no virtual machine, no runtime reflection, deterministic cleanup, direct C interop.
6. **A helpful compiler.** Every diagnostic explains the problem and suggests a fix.
7. **One toolchain.** The `chi` command builds, runs, tests, formats, documents and manages packages.

### 1.2 Where the ideas come from [Decided]

| Source | What Chimera takes |
|---|---|
| C# | Braces on their own lines, `struct`, `interface`, `enum`, `switch` expressions with `=>` arms and `when` guards, `try`/`catch`, `lock`, `?.` and `??`, named arguments written `name: value`, expression-bodied members, `///` doc comments |
| TypeScript | `function`, `name: Type` annotations, return types after a colon, interfaces without an `I` prefix, arrow lambdas, object literals checked against a declared type, `import` and `export` |
| Swift | Value types with copy-on-write, `T?` optionals, leading-dot enum cases (`.Done`), enums with associated data, wrapping operators `&+`, reference counting instead of a garbage collector |
| Go, Crystal | `spawn` on any function with no `async` keyword, lightweight tasks (Crystal also compiles through LLVM) |
| Zig | Errors as plain return values with compiler-inferred error sets, `test` blocks next to the code |
| Odin | `name: Type = value` and `name := value` declarations |
| Elm, Rust | Compiler messages that explain the problem and suggest fixes |

### 1.3 Not in version 1 [Proposed]

- Inheritance (use interfaces and composition)
- A garbage collector, or runtime reflection
- Function overloading and operator overloading
- Macros, or compile-time code execution beyond constant initializers
- `async`/`await` function coloring
- `any` or `dynamic` types
- Inline assembly
- Task cancellation

---

## 2. A Tour of Chimera [Decided]

This small to-do program touches most of the language: enums with data, structs, interfaces, optionals, errors, `switch`, lambdas, top-level variables, concurrency and tests.

```chimera
import std.fs

/// Ordered from least to most urgent, so sorting by priority just works.
enum Priority
{
    Low
    Medium
    High
}

enum Status
{
    Open
    Doing(progress: int)
    Done
}

enum ParseError impl Error
{
    Empty
    Unknown(text: string)
}

interface Describable
{
    describe(): string
}

struct Todo impl Describable
{
    title: string
    priority: Priority = .Medium
    status: Status = .Open
    assignee: string?

    isDone: bool => status == .Done

    describe(): string
    {
        var state := switch (status)
        {
            .Open => "not started"
            .Doing(p) when p >= 90 => "almost done"
            .Doing(p) => "{p}% done"
            .Done => "finished"
        }
        var who := assignee ?? "nobody"
        return "{title}: {state} ({who})"
    }
}

var dataFile := "todos.json"
var backupFile := "todos.backup.json"

mut var saveCount := 0
mut var backupsLeft := 3

function parsePriority(text: string): Priority or ParseError
{
    var key := text.trim().toLower()
    return switch (key)
    {
        "" => throw .Empty
        "low" => .Low
        "medium" => .Medium
        "high" => .High
        _ => throw .Unknown(key)
    }
}

function printAll<T impl Describable>(items: T[], numbered: bool = true)
{
    for (item, i in items)
    {
        var bullet := numbered ? "{i + 1}." : "-"
        print("{bullet} {item.describe()}")
    }
}

function save(json: string)
{
    fs.write(dataFile, json)
    saveCount += 1
}

function tryBackup(json: string): bool
{
    lock (backupsLeft)
    {
        if (backupsLeft == 0)
        {
            return false
        }
        backupsLeft -= 1
    }
    fs.write(backupFile, json)
    return true
}

function main()
{
    mut var todos: Todo[] = [
        { title: "Write the parser", status: .Doing(95), assignee: "Ada" },
        { title: "Pick a logo" },
    ]

    var level := parsePriority("HIGH")
    todos.push({ title: "Ship v1.0", priority: level })

    try
    {
        var p := parsePriority("whenever")
        print("Got {p}")
    }
    catch (error: ParseError)
    {
        switch (error)
        {
            .Unknown(text) => print("'{text}' isn't a priority")
            .Empty => print("No priority given")
        }
    }

    mut var draft := todos[0]
    draft.title = "Rewrite the parser"
    print("Draft: {draft.title}, original: {todos[0].title}")

    var pending := todos
        .filter(t => !t.isDone)
        .sortBy(t => t.priority, descending: true)

    printAll(pending)
    var upNext := pending.first?.title ?? "nothing!"
    print("Up next: {upNext}")

    var json := todos.toJson()
    var saving := spawn save(json)
    var backup := spawn tryBackup(json)
    await saving
    var backedUp := await backup
    print("Saved {saveCount} time(s), backup made: {backedUp}")
}

test "priorities ignore case and spaces"
{
    assert(parsePriority("  HiGh ") == .High)
}

test "nonsense is rejected"
{
    assertThrows(ParseError.Unknown("soon"), () => parsePriority("soon"))
}
```

`chi run` prints:

```text
'whenever' isn't a priority
Draft: Rewrite the parser, original: Write the parser
1. Ship v1.0: not started (nobody)
2. Write the parser: almost done (Ada)
3. Pick a logo: not started (nobody)
Up next: Ship v1.0
Saved 1 time(s), backup made: true
```

It also writes `todos.json` and `todos.backup.json`, each containing exactly:

```text
[{"title":"Write the parser","priority":"Medium","status":{"case":"Doing","progress":95},"assignee":"Ada"},{"title":"Pick a logo","priority":"Medium","status":{"case":"Open"},"assignee":null},{"title":"Ship v1.0","priority":"High","status":{"case":"Open"},"assignee":null}]
```

`chi test` prints:

```text
PASS  priorities ignore case and spaces
PASS  nonsense is rejected

2 passed, 0 failed
```

Things to notice, with the sections that define them:

- Nothing runs outside `main`. Top-level variables hold values known at compile time (4.5).
- `var` never changes; `mut var` can (5). `:=` lets the compiler infer the type.
- Enums carry data, and `switch` must cover every case (9, 12). `.Doing` is short for `Status.Doing` because the type is known (7.10).
- `parsePriority` declares its errors with `or`, which also lets `throw .Empty` use the leading dot. `save` and `main` say nothing: their errors are inferred (16).
- There is no `try` on individual calls. `try` is only a block (16.6).
- `draft` is a copy; changing it leaves `todos[0]` alone (11.8).
- `spawn` starts a task with no `async` keyword anywhere (17). `saveCount += 1` is safe from any task, and `lock` protects the multi-statement update in `tryBackup` (17.6).
- `sortBy` is stable, which is why "Write the parser" stays ahead of "Pick a logo" (6.8).

---

## 3. Source Files and Lexical Structure

### 3.1 Files [Decided]

- Chimera source files use the `.chi` extension.
- Files are UTF-8. **[Proposed]** A byte-order mark is a compile error.
- Lines may end with LF or CRLF.
- Each file is one module (4.1).

### 3.2 Statements, line breaks and semicolons [Proposed]

The owner hasn't confirmed whether semicolons should be optional or required (Appendix D). Until then:

- A statement ends at the end of its line.
- A semicolon may end a statement explicitly. It is only needed to put two statements on one line, and the formatter splits such lines.
- The formatter removes semicolons at the ends of lines.

A line break does **not** end a statement in these cases. The parser applies them, because only the parser knows whether it is reading a type or an expression (`string?` at the end of a field is a type, not a conditional operator):

1. The line break is inside `( )`, inside `[ ]`, or inside an object literal `{ }`. Inside a block `{ }`, line breaks are significant again, even when that block sits inside parentheses (as in a lambda body).
2. The line ends with a token that can't end an expression: a binary operator, `=`, `:=`, a compound assignment operator, `=>`, `.`, `?.`, `,`, the `?` or `:` of a conditional expression, `as`, `is` or `in`.
3. The next non-blank line starts with `.` or `?.` (method chaining), except when that line starts a new `switch` arm (9.4).
4. The next non-blank line starts with an operator that can't begin an expression: `&&`, `||`, `??`, `*`, `/`, `%`, `==`, `!=`, `===`, `!==`, `<`, `>`, `<=`, `>=`, `|`, `^`, `?`, `:`, `=>`, `as` or `is`. Inside an `unsafe` block, `*` can begin one, reading or writing through a pointer, so there a line starting with `*` starts a new statement, as in `*result = value`; a multiplication continues across lines with `*` at the end of the line instead.
5. The next non-blank line starts with `{` and the construct being parsed requires a body or block there: a type declaration, a function or method with a body, `if`, `else`, a loop, `switch`, `try`, `catch`, `finally`, `lock`, `unsafe`, `test`, or a lambda after `=>`. This is what makes braces on their own lines (8.1) work.
6. The previous line ends with `}` and the next non-blank line starts with `else`, `catch`, `finally`, or the `while` that closes a `do` loop.

A line that starts with anything else (an identifier, literal, keyword, `-`, `+`, `!`, `~`, `&`, `(`, `[` or `{`) starts a new statement. Blank lines and comment-only lines are skipped when applying these rules.

```chimera
var total := price * quantity +
    shipping                        // continues: the previous line ended with `+`

var names := people
    .filter(p => p.isActive)        // continues: the line starts with `.`
    .map(p => p.name)

var ready := isLoaded
    && hasPermission                // continues: the line starts with `&&`
```

### 3.3 Comments

- `//` starts a comment that runs to the end of the line. **[Decided]**
- `/* ... */` is a block comment. **[Proposed]** Block comments nest, so code that already contains comments can be commented out.
- `///` is a documentation comment. It attaches to the declaration that follows and is written in Markdown, not XML. **[Decided]**

### 3.4 Identifiers and naming

- **[Proposed]** Identifiers match `[A-Za-z_][A-Za-z0-9_]*` (ASCII only in version 1). A lone `_` is not an identifier; it is the wildcard pattern.
- **[Decided]** Naming conventions:

| Kind | Convention | Examples |
|---|---|---|
| Types, interfaces, enum cases | PascalCase | `Todo`, `Describable`, `Doing` |
| Functions, methods, variables, fields, parameters, properties | camelCase | `parsePriority`, `isDone`, `saveCount` |
| Modules and file names | lowercase, words joined with `_` | `todo_list.chi` |

- **[Proposed]** The compiler warns (CHI0300) when a declaration breaks these conventions. The parser never depends on them.

### 3.5 Keywords

Reserved words, which can't be used as identifiers:

```text
as          await       break       catch       class       constructor
continue    defer       destructor  do          else        enum
export      extension   false       finally     for         function
if          impl        import      in          interface   is
lock        mut         null        or          private     return
shared      spawn       static      struct      switch      this
throw       true        try         unsafe      var         void
weak        when        while       with
```

- `test` is a contextual keyword: it is special only at the top level of a file, followed by a string literal. `from` is one too: it is special only in `import { ... } from module`, and is an ordinary name everywhere else, as in `span(from: 1, to: 5)`.
- The built-in type names (`bool`, `int`, `float`, `i8`, `i16`, `i32`, `i64`, `u8`, `u16`, `u32`, `u64`, `isize`, `usize`, `f32`, `f64`, `char`, `string`) are predeclared names. They aren't keywords, but they can't be redeclared.
- `class`, `constructor`, `defer`, `destructor`, `extension`, `finally`, `private`, `shared`, `static`, `weak` and `with` belong to **[Proposed]** features.

### 3.6 Literals

**Integers.** **[Decided]** Digit separators. **[Proposed]** Everything else.

| Form | Examples |
|---|---|
| Decimal | `42`, `1_000_000` |
| Hexadecimal | `0xFF`, `0xFFFF_FFFF` |
| Binary | `0b1010_0001` |
| Octal | `0o755` |

Underscores may appear between digits. An integer literal takes the type its context expects (`var port: u16 = 8080`), or `int` if nothing is expected. A literal that doesn't fit its type is a compile error.

**Floating point [Proposed]:** `3.14`, `1e9`, `2.5e-3`, `1_000.5`. A digit is required on both sides of the decimal point (`.5` and `5.` are invalid), so literals never collide with member access or ranges. A float literal takes the expected type (`f32` or `f64`), or `float`.

**Booleans and null [Decided]:** `true`, `false`, `null`.

**Characters [Proposed]:** `'a'`, `'\n'`, `'\u{1F600}'`, of type `char`.

**Strings [Decided]:** double quotes. Every string can interpolate: `{expression}` inserts the value of any expression, converted with `toString()` (11.9). There is no `$` prefix and there are no backtick strings.

```chimera
var name := "Ada"
print("Hello, {name}! You have {messages.length} new messages.")
```

Escape sequences [Proposed]:

| Escape | Meaning |
|---|---|
| `\\` | backslash |
| `\"` | double quote |
| `\{` and `\}` | literal braces |
| `\n`, `\r`, `\t` | line feed, carriage return, tab |
| `\0` | NUL |
| `\u{...}` | Unicode scalar value, 1 to 6 hex digits |

Interpolation rules [Proposed]:

- The expression inside `{ }` may contain nested braces and nested string literals; the lexer tracks nesting.
- There are no format specifiers in version 1. Format with methods instead, such as `price.format(decimals: 2)`.
- A regular string can't contain a raw line break. Use `\n` or a raw string.

**Raw strings [Proposed]**, based on C# raw string literals: `"""` followed by a line break, the content, and a closing `"""` on its own line. The closing delimiter's indentation is removed from every content line. Raw strings have no escapes and no interpolation, which suits JSON, regular expressions and templates. A raw string can also fit on one line: `"""` followed by content ends at the next `"""` on the same line, as in `"""\d{4}-\d{2}"""`. To put `"""` inside a raw string, open and close it with more quotes: `""""a """ inside""""`. On one line, a longer run of quotes closes the string with its last ones, so the content can end with a quote.

```chimera
var sample := """
    {"title": "Write the parser", "done": false}
    """
```

### 3.7 Operators and punctuation

```text
+    -    *    /    %    &+   &-   &*
&    |    ^    ~    <<   >>
==   !=   ===  !==  <    >    <=   >=
&&   ||   !
??   ?.   ?    :
..<  ..=
=    :=   +=   -=   *=   /=   %=   &=   |=   ^=   <<=  >>=  ??=
=>   .    ,    (    )    [    ]    {    }    @    ;
```

Their meaning and precedence are defined in section 7.

---

## 4. Program Structure

### 4.1 Modules and packages [Proposed]

- Every `.chi` file is a module.
- A package is a directory with a `chimera.toml` manifest and a `src/` directory (22.2).
- A module's path is its file path inside `src/`, without the extension, with `/` replaced by `.`. The file `src/models/todo.chi` is the module `models.todo`.
- Modules may import each other in cycles. Nothing runs when a module is imported, so there is no initialization order to get wrong.
- The standard library is the package `std`, which is always available.

### 4.2 Imports

```chimera
import std.fs                                  // [Decided] binds the name `fs`
import std.http as web                         // [Proposed] binds `web`
import { Todo, Priority } from models.todo     // [Proposed] binds `Todo` and `Priority`
```

- **[Proposed]** Imports come before every other declaration in a file. The formatter sorts them.
- **[Proposed]** An unused import is warning CHI0301.

### 4.3 Visibility

- **[Decided]** A top-level declaration is private to its module unless it is marked `export`.
- **[Proposed]** Members of structs, classes, enums and interfaces are public unless marked `private` (11.7). Enum cases are always as visible as their enum.

```chimera
export struct Todo
{
    title: string
    private revision: int = 0
}
```

### 4.4 What can appear at the top level [Decided]

Only declarations:

- imports
- variable declarations, with `var` or `mut var` (4.5)
- functions, structs, classes, enums, interfaces and extensions
- `test` blocks (20)

Executable statements (calls, assignments, loops and so on) can't appear outside a function. They are compile error CHI0006, which suggests moving the code into `main`.

### 4.5 Top-level variables [Decided]

```chimera
var dataFile := "todos.json"          // never changes
var maxRetries: int = 3
mut var saveCount := 0                // can change; protected for concurrent use (17.6)
mut var config: Config?               // starts as null; assigned inside main
```

- A top-level initializer must be something the compiler can compute on its own. **[Proposed]** Exactly: literals; arithmetic, bitwise, comparison and logical operators applied to constants (but not `<`, `>`, `<=` or `>=` on an enum with an order of its own, 13.6); string concatenation and interpolation of constants; references to other immutable top-level variables; and list, map, tuple, struct and enum literals built from constants. Function calls are not allowed (CHI0007).
- This rule is what guarantees that nothing runs before `main`: initial values are baked into the program's data, so there is no startup code at all.
- A top-level variable of optional type may leave out its initializer; it starts as `null`.
- A value that is only known at runtime, such as the contents of a configuration file, is assigned inside `main`, where the assignment is visible.
- A cycle between initializers is a compile error.
- **[Proposed]** A top-level `mut var` can't hold a plain `class` instance (CHI0035), because other tasks could use it at the same time, nor a function or an interface value with one in it (17.4). A `shared class` is allowed (14.6).

### 4.6 The `main` function [Decided]

Every executable program has exactly one function named `main`; a library has none. A missing or duplicate `main` in an executable is compile error CHI0008. `main` is a plain function: there's no class around it.

```chimera
function main()
{
    print("Hello, world!")
}
```

**[Proposed]** `main` may also take the command-line arguments, return an exit code, or both:

```chimera
function main(args: string[]): int
{
    if (args.isEmpty)
    {
        printError("usage: greet <name>")
        return 2
    }
    print("Hello, {args[0]}!")
    return 0
}
```

- `args` doesn't include the program's own path; use `env.programPath` for that.
- An error that escapes `main` ends the program. The runtime prints it to standard error and exits with code 1. The compiler lists which error types can do this as note CHI0400, and editors show the list on `main` (16.7).

### 4.7 Program lifecycle [Proposed]

1. The runtime starts: memory, the task scheduler and trap handlers.
2. `main` runs as the first task.
3. When `main` returns, every task it started has already finished (17.3).
4. Standard output and standard error are flushed.
5. The process exits with one of these codes:

| Situation | Exit code |
|---|---|
| `main` returned normally | 0 |
| `main` returned an `int` | that value |
| An error escaped `main` | 1 |
| A trap occurred (16.1) | 70 |

---

## 5. Variables [Decided]

### 5.1 Declaring variables

```chimera
var myInt: int = 0          // immutable, type written out
var myInt := 0              // immutable, type inferred as int
mut var counter: int = 0    // mutable, type written out
mut var counter := 0        // mutable, type inferred
```

- `var` declares a variable that can't change. `mut var` declares one that can.
- `: Type = value` writes the type out. `:= value` lets the compiler infer it.
- `var x = 0` (no type and no `:=`) is compile error CHI0001, which suggests `var x := 0`. C# and JavaScript developers will type it out of habit, so the message must be clear and the editor fix must be one click.
- `let` and `const` are not keywords. Using them is compile error CHI0004, which explains `var` and `mut var`.

### 5.2 Initialization and inference

- **[Proposed]** Every local variable is initialized where it is declared, except variables of optional type, which start as `null`.
- `:=` takes the type of the initializer. Literals default to `int`, `float`, `string`, `char` and `bool`.
- Some initializers can't decide a type on their own, so they need a written type: `[]`, `[:]`, `null`, a leading-dot member such as `.Medium`, and object literals.

```chimera
var empty: string[] = []
var level: Priority = .Medium
var todo: Todo = { title: "Pick a logo" }
```

### 5.3 What "can't change" means

For values (everything except class instances, see 14), `var` makes the whole value immutable:

```chimera
var todos: Todo[] = [{ title: "Write the parser" }]
todos.push({ title: "Pick a logo" })     // error CHI0003: `todos` was declared with `var`
todos[0].title = "Rename"                // error CHI0002

mut var list := todos                    // a copy; changing it never affects `todos`
list.push({ title: "Pick a logo" })      // fine
```

For a class instance, `var` means the variable always refers to the same object. Whether the object itself can change is decided by its `mut` fields (14.2).

### 5.4 Assignment

- Assignment is a statement, never an expression, so `if (x = 5)` can't compile (CHI0029).
- Assignment operators: `=`, `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`, `>>=`, `??=`.
- `:=` only declares. It never assigns to an existing variable.
- **[Proposed]** There are no `++` or `--` operators. Write `count += 1`.

### 5.5 Scope and shadowing [Proposed]

- A variable is visible from its declaration to the end of the enclosing block.
- Declaring a local variable or parameter with the same name as another local variable or parameter that is still in scope is compile error CHI0030, as in C#.
- A local may share its name with a top-level declaration or a field; the local wins. Use `this.name` for the field, or the module name for the top-level declaration.
- Inside a type's methods, its fields, methods and static members hide imported modules and the module's own name, even before a `.`: in a struct with a field `net`, `net.port` reads the field where `std.net` is imported. Import the module under another name (`import std.net as network`) to use both.

---

## 6. Types

### 6.1 Value types and reference types [Decided]

| Kind | Types | Assigning or passing |
|---|---|---|
| Value types | all built-in types, structs, enums, tuples, optionals, lists, maps, sets | copies the value (cheaply, with copy-on-write, 18.2) |
| Reference types | classes (14) | copies the reference; both refer to the same object |

No type inherits from another.

### 6.2 Built-in types

**[Decided]** `int` and `float` are 64-bit, and sized types exist. **[Proposed]** The rest of the table.

| Type | Description |
|---|---|
| `bool` | `true` or `false` |
| `int` | 64-bit signed integer; the same type as `i64` |
| `float` | 64-bit IEEE 754 floating point; the same type as `f64` |
| `i8`, `i16`, `i32`, `i64` | signed integers of that many bits |
| `u8`, `u16`, `u32`, `u64` | unsigned integers of that many bits |
| `isize`, `usize` | pointer-sized signed and unsigned integers |
| `f32`, `f64` | 32-bit and 64-bit floating point |
| `char` | one Unicode scalar value (32 bits) |
| `string` | immutable UTF-8 text |
| `void` | no value; used only as a return type and in `Task<void>` |
| `never` | **[Proposed]** the result of a function that never returns, such as `process.exit`: a call to it ends the path it's on, like `throw`, so code after it needs no `return`, and it fits wherever any type is expected. A `never` function must end every path with such a call, a `throw` or a `while (true)` loop without `break` |

### 6.3 Integer arithmetic

**[Decided]** Overflow traps, and `&+`, `&-`, `&*` wrap. **[Proposed]** The details.

- `+`, `-` and `*` trap (16.1) on overflow, for every integer type.
- `&+`, `&-` and `&*` wrap around on overflow instead (two's complement).
- `/` and `%` trap on division by zero, and when dividing the minimum signed value by `-1`.
- Integer division truncates toward zero. The sign of `%` follows the left operand, as in C# and JavaScript.
- `<<` and `>>` trap when the shift amount is negative or not smaller than the bit width. `>>` is arithmetic for signed types and logical for unsigned types. Bits shifted out are discarded.
- There is no exponent operator; use `math.pow`.

### 6.4 Floating point [Proposed]

- IEEE 754 semantics. Division by zero produces infinity or NaN and doesn't trap.
- `NaN == NaN` is `false`.
- Converting a float to text (interpolation, `toString()`, `print`) uses the shortest form that reads back as the same value, as JavaScript does, plus `.0` when the result would otherwise look like an integer. Examples: `7.0`, `0.1`, `3.14159`, `0.30000000000000004`, `1e+21`, `NaN`, `Infinity`, `-Infinity`.

### 6.5 Numeric conversions [Proposed]

Conversions that can never lose information happen automatically:

| From | Converts automatically to |
|---|---|
| `i8` | `i16`, `i32`, `i64`, `isize`, `f32`, `f64` |
| `i16` | `i32`, `i64`, `isize`, `f32`, `f64` |
| `i32` | `i64`, `isize`, `f64` |
| `u8` | `u16`, `u32`, `u64`, `usize`, `i16`, `i32`, `i64`, `isize`, `f32`, `f64` |
| `u16` | `u32`, `u64`, `usize`, `i32`, `i64`, `f32`, `f64` |
| `u32` | `u64`, `usize`, `i64`, `f64` |
| `f32` | `f64` |

- Everything else needs `as`, which is checked: it traps if the value doesn't fit the target type (`300 as u8`, `-1 as u32`).
- Float to integer conversion truncates toward zero, and traps on NaN, infinity, or values out of range.
- To keep only the low bits of an integer on purpose, mask first: `(x & 0xFF) as u8`.
- `as` also converts a list or fixed-size array of numbers element by element, into a new one: `readings as f32[]`, `corners as i32[4]`. Each element is checked as a single `as` is.
- `int` doesn't convert to `float` automatically, because an `int` above 2^53 can't be represented exactly. Write `count as float`.
- When an operator mixes two numeric types, the narrower operand converts automatically if the table allows it. Otherwise it's compile error CHI0021, which suggests `as`.

### 6.6 Characters and strings [Proposed]

- A `string` holds UTF-8 text. Strings are values: assigning or passing one never lets anyone else change it.
- `text.length` is the number of `char`s (Unicode scalar values). `text.byteLength` is the number of UTF-8 bytes.
- Strings can't be indexed with `text[i]`, which would hide a slow walk through the text and could split characters. Use `text.chars()`, `text.slice(from:, to:)` or `text.bytes()`.
- `+` joins two strings. Adding a string and a non-string is compile error CHI0020, which suggests interpolation (`"total: {count}"`), so `"1" + 1` can never quietly produce `"11"`.
- **[Proposed]** `text += more` and `text = text + more` on a local variable add to the string in place when nothing else holds it, so building a string piece by piece in a loop takes time in proportion to its final length. `list.join(separator)` also copies each piece once.
- `==` compares contents. `<`, `>`, `<=` and `>=` compare by Unicode scalar values, not by locale.
- `toLower()` and `toUpper()` use the culture-independent Unicode case mapping.
- **[Proposed]** `character.code` is a `char`'s Unicode scalar value as an `int`, and `char.fromCode(code)` is the `char` for a scalar value, or `null` for a surrogate or a number outside 0 to 0x10FFFF.

### 6.7 Optionals [Decided]

- `T?` holds either a `T` or `null`. There is one `null` and no `undefined`.
- A non-optional type can never hold `null`, so null crashes can't happen.
- A `T` converts automatically to `T?`. `T??` isn't allowed.
- **[Proposed]** So a lookup that may find nothing in a collection of optionals, such as `get`, `first`, `last`, `pop` or `find` on a `string?[]`, or `map[key]` on a `Map<string, int?>`, gives the element's own type: `null` means that there was no element or that the element was `null`.
- A `T?` can't be used as a `T` until it has been checked (CHI0014). The ways to check:

```chimera
var who := todo.assignee ?? "nobody"                  // default value
var length := todo.assignee?.length                   // int?: null if there's no assignee
if (todo.assignee != null)
{
    print(todo.assignee.toUpper())                    // narrowed to string here (7.12)
}
var owner := todo.assignee ?? throw MissingOwner(title: todo.title)    // fail with an error
```

### 6.8 Lists and fixed-size arrays

**Lists `T[]`** are ordered, growable collections with value semantics. **[Decided]**

```chimera
mut var scores: int[] = [90, 72, 85]
scores.push(100)
var first := scores[0]           // traps if the index is out of range
var maybe := scores.get(10)      // int?: null when out of range
```

**[Proposed]** details:

- Indexes are `int` and start at 0. `list[i]` traps when `i` is out of range; `list.get(i)` returns `T?`.
- Mutating operations (`push`, `pop`, `insert`, `removeAt`, `clear`, assigning to `list[i]`) need a mutable list: a `mut var`, a `mut` parameter, or `this` inside a `mut` method.
- Methods such as `filter`, `map` and `sortBy` return new lists and never change the original. `sortBy` is stable.
- `list[1..<3]` returns a new list with the elements at indexes 1 and 2. It traps if the range is out of bounds.
- `a + b` is a new list with the elements of `a` and then those of `b`, which must be a list of the same type. `list.append(items)` adds every element of `items` in place, and `list += items` does the same, so building a list with `+=` in a loop takes time in proportion to its final length.

**Fixed-size arrays `T[N]` [Proposed]** have a length fixed at compile time and are stored inline, with no heap allocation. They are mainly for low-level code.

```chimera
var rgb: u8[3] = [255, 128, 0]
var buffer: u8[256] = .filled(0)
```

### 6.9 Maps and sets [Proposed]

```chimera
mut var ages: Map<string, int> = ["Ada": 36, "Grace": 45]
ages["Linus"] = 28
var adaAge := ages["Ada"]                 // int?: null when the key is missing
var empty: Map<string, int> = [:]

var tags: Set<string> = ["urgent", "home"]
```

- Map keys and set elements must be hashable (13.6).
- Maps and sets iterate in insertion order, so output is predictable.
- Iterating a map gives `(key, value)` tuples: `for ((name, age) in ages)`.
- A list literal becomes a `Set<T>` when a set is expected.

### 6.10 Tuples [Proposed]

```chimera
function minMax(values: int[]): (min: int, max: int)
{
    // ...
}

var (low, high) := minMax(scores)
var range := minMax(scores)
print("{range.min} to {range.max}")
```

- Tuple types are written `(int, string)`, optionally with labels: `(min: int, max: int)`.
- Tuple values are written `(1, "a")` and have at least two elements. Their elements can be labeled, as in `(min: 1, max: 9)`, which gives a tuple of type `(min: int, max: int)`. Where a tuple type is expected, a labeled element must have the label that type gives it; an element without one takes the expected type's label.
- Elements are read by label or by destructuring with `var (a, b) := ...`. There is no positional `.0` access in version 1.
- `(a, b) = value` assigns a tuple's elements to places that already exist: `mut` variables, fields and elements, or `_` to skip one. The whole tuple is worked out first, then the places are assigned from left to right, so `(a, b) = (b, a)` swaps. Only `=` assigns to a tuple of places.

### 6.11 Function types

**[Decided]** `=>` arrow syntax. **[Proposed]** The details.

```chimera
var square: (int) => int = x => x * x
var parse: (string) => Priority or ParseError = parsePriority
var onDone: () => void = () => print("done")
```

- Function types are written `(ParameterTypes) => ReturnType`, optionally followed by `or ErrorType` (16.5).
- A function value stored in a variable, field or collection must declare its errors in its type, because inference can't see through stored function values (16.4). So must one that's returned, or passed to a function that keeps it (16.9).
- A field that holds a function is called like a method: `renderer.link(target)` calls the function in the field `link`, when the type has no method of that name.

### 6.12 Other types

- Pointer types `T*` exist only for `unsafe` code (19.2).
- `Task<T>` is the type of a running task (17.2).
- Interfaces can be used as types (13.4).

### 6.13 Type identity [Proposed]

- Structs, enums, classes and interfaces are nominal: two declarations with the same shape are still different types.
- Lists, maps, sets, optionals, tuples and function types are structural: `int[]` is the same type everywhere.

---

## 7. Expressions and Operators

### 7.1 Precedence [Proposed]

From highest to lowest:

```text
level  operators                                          associativity
 1     f(...)   a[...]   a.b   a?.b                        left
 2     !x   -x   ~x   await x   spawn f(...)   &x   *p      prefix (&x and *p only in unsafe code)
 3     as                                                 left
 4     *   /   %   &*                                     left
 5     +   -   &+   &-                                    left
 6     <<   >>                                            left
 7     &                                                  left
 8     ^                                                  left
 9     |                                                  left
10     ..<   ..=                                          none
11     <   >   <=   >=   is                                none
12     ==   !=   ===   !==                                none
13     &&                                                 left
14     ||                                                 left
15     ??                                                 right
16     condition ? a : b                                  right
17     x => ...   (lambda)                                right
```

Deliberate differences from C# and JavaScript:

- Bitwise operators bind more tightly than comparisons, so `flags & mask == 0` means `(flags & mask) == 0`.
- Comparisons and equality don't chain: `a < b < c` and `a == b == c` are compile errors.
- Assignment isn't an operator at all (5.4).

### 7.2 Evaluation order [Proposed]

- Operands and arguments are evaluated left to right, each exactly once.
- An assignment evaluates what its place needs (an index, a map key, the object a field is in), then the value, and only then finds the place and writes to it. So `items[i] = next()` writes to the list as `next` left it, even if `next` changed, grew or replaced that list. The same goes for a `mut` argument, whose place is found once every argument has been evaluated, and for the receiver of a method that changes it. If the place is in an optional that became `null` meanwhile, that's a trap.
- `x += value` reads `x` first, then evaluates `value`, as `x = x + value` does. On a list, it appends to the list as `value` left it.
- `&&`, `||`, `??` and `?.` short-circuit.

### 7.3 Equality and comparison

- **[Decided]** `==` and `!=` compare values: numbers, strings by content, optionals, lists, maps, sets and tuples element by element, structs field by field, and enums by case and data. Structs and enums get `==` automatically when all their fields support it (11.9).
- **[Proposed]** `===` and `!==` ask "is this the same object?" and only work on class instances. Using them on values is compile error CHI0016. Classes don't support `==` in version 1 (14.3).
- **[Proposed]** `<`, `>`, `<=` and `>=` work on numbers, `char`, `string`, enums without associated data (by declaration order, unless they declare another, 13.6), and types that implement `Comparable<T>` (13.6).

### 7.4 Optional operators [Decided]

| Expression | Meaning |
|---|---|
| `a?.b` | `null` if `a` is `null`, otherwise `a.b` (the result is optional) |
| `a ?? b` | `a` if it isn't `null`, otherwise `b` |
| `a ?? throw e` | `a` if it isn't `null`, otherwise throws `e` **[Proposed]** |
| `x ??= v` | assigns `v` to the mutable optional `x` if `x` is `null` |

### 7.5 Conditional expressions [Decided]

`condition ? a : b`. The condition must be a `bool`.

### 7.6 No truthiness [Decided]

Conditions (`if`, `while`, `? :`, `&&`, `||`, `!`) accept only `bool`. `if (items)` is compile error CHI0015, which suggests `if (!items.isEmpty)`.

### 7.7 String interpolation [Decided]

See 3.6. Interpolated values are converted with `toString()` (11.9).

### 7.8 Object literals and `with`

**[Decided]** Object literals. **[Proposed]** Shorthand and `with`.

An object literal builds a struct (or a class, 14) when the expected type is known:

```chimera
var todo: Todo = { title: "Write the parser", status: .Doing(95) }
todos.push({ title: "Ship v1.0", priority: level })    // the type comes from `todos`
```

- Fields with defaults may be left out. Leaving out a required field is CHI0024.
- `{ title }` is shorthand for `{ title: title }`.
- Right after `=>`, `{` always starts a block, so a lambda that returns an object literal wraps it in parentheses: `t => ({ title: t })`. This is the same rule as TypeScript. Forgetting the parentheses is CHI0028.
- `value with { field: newValue }` copies a value with some fields changed, as in C#:

```chimera
var finished := todo with { status: .Done }
```

### 7.9 List, map and tuple literals

`[1, 2, 3]`, `["a": 1]`, `[:]` and `(1, "a")`. Trailing commas are allowed. See 6.8 to 6.10.

### 7.10 Leading-dot members [Decided]

When the expected type is known, `.Name` refers to an enum case or a static member of that type:

```chimera
var level: Priority = .High
var isUrgent := todo.priority == .High
var buffer: u8[64] = .filled(0)
```

The expected type comes from: a variable, field, parameter or return type; the other side of `==`, `!=` or `??`; the subject of a `switch`; the element type of a list literal; or, for `throw .Case`, the single error type of a function with an explicit error contract (16.5). Without an expected type, write the full name, such as `Priority.High` (CHI0027).

### 7.11 Calls [Decided]

Named arguments are written `name: value`. See 10.3.

### 7.12 `is` and narrowing [Proposed]

`expression is pattern` tests a value against a pattern (9.1) and produces a `bool`. Names bound by the pattern can be used wherever the test is known to be true:

```chimera
if (todo.status is .Doing(progress) && progress >= 50)
{
    print("more than halfway: {progress}%")
}
```

The compiler also narrows optionals after null checks. Where a check proves a value isn't `null`, its type is the non-optional `T`:

```chimera
if (todo.assignee == null)
{
    return
}
print(todo.assignee.toUpper())       // string, not string?
```

Narrowing applies to `var` variables and parameters, to fields reached only through them, and to local `mut var`s until they are next assigned, passed as a `mut` argument or have their address taken (19.2). A `mut` method called on a value ends it for the value's fields. A loop's body can run again after what it changes, so a check before the loop doesn't count for `mut var`s in it, and `catch`, `finally` and `defer` can't rely on a check of anything the code before them changes. Narrowing never applies to top-level `mut var`s or class fields, which another task could change.

### 7.13 Conversions with `as` [Proposed]

`value as Type` converts numbers and lists and fixed-size arrays of numbers (checked, 6.5) and, inside `unsafe` code, pointers (19.2). It is not a general cast between unrelated types.

### 7.14 `throw` as an expression [Proposed]

`throw` can appear where an expression is expected in exactly these places: the right side of `??`, a `switch` arm, a branch of `? :`, and the body of an expression-bodied function or lambda.

### 7.15 Expression statements [Proposed]

Only these expressions can stand alone as statements: calls, `await`, `spawn` and `throw`. Anything else is an unused value, compile error CHI0025. Assignments are statements of their own (5.4).

---

## 8. Statements and Control Flow

### 8.1 Blocks and braces [Decided]

Every brace that opens a scope goes on its own line (Allman style). That covers type bodies, function bodies, `if`, `else`, loops, `switch`, `try`, `catch`, `finally`, `lock`, `unsafe` and `test`. Braces are required even around a single statement, which rules out the "goto fail" class of bugs.

**[Proposed]** Braces and brackets inside expressions stay inline, because they hold data rather than open a scope: object literals, list and map literals. An empty block may be written `{ }` on one line.

### 8.2 `if` [Decided]

```chimera
if (temperature > 30)
{
    print("hot")
}
else if (temperature < 10)
{
    print("cold")
}
else
{
    print("mild")
}
```

The condition must be a `bool` and is always in parentheses.

### 8.3 `while` and `do`/`while`

```chimera
mut var attempts := 0
while (attempts < 3)
{
    attempts += 1
}

do
{
    attempts -= 1
}
while (attempts > 0)
```

`do`/`while` is **[Proposed]**.

### 8.4 `for` [Decided]

There is a single loop for collections, written with `in`. It works on lists, arrays, ranges, `text.chars()`, maps and sets.

```chimera
for (todo in todos)
{
    print(todo.title)
}

for (todo, i in todos)              // optional second name: the index, starting at 0
{
    print("{i + 1}. {todo.title}")
}

for (i in 0..<10)                   // 0 to 9
{
    print(i)
}

for (i in 1..=10)                   // 1 to 10
{
    print(i)
}

for ((name, age) in ages)           // map entries are (key, value) tuples
{
    print("{name} is {age}")
}
```

- **[Proposed]** Ranges are always written with `..<` (end excluded) or `..=` (end included). There is no bare `..`, so it's always obvious whether the end is included.
- Loop variables are immutable.
- The loop iterates over the value the collection had when the loop started. Changing the collection inside the loop doesn't affect the iteration, because values are copied (cheaply, 18.2).
- **[Proposed]** A loop also works on any type that implements the prelude's `Iterator<T>`, whose `mut next(): T?` gives the next value or `null` at the end. The loop calls `next` on a copy of the value until it gives `null`, so looping over a struct iterator doesn't use it up, while a class iterator, being a reference, is used up. An iterator of optional values can't be looped over, since `null` would end it.

```chimera
struct Countdown impl Iterator<int>
{
    current: int

    mut next(): int?
    {
        if (current == 0)
        {
            return null
        }
        current -= 1
        return current + 1
    }
}

for (n in Countdown(current: 3))    // 3, 2, 1
{
    print(n)
}
```

### 8.5 `break`, `continue` and labels

`break` leaves the innermost loop, and `continue` skips to its next iteration. **[Proposed]** A loop can be labeled so an inner loop can leave it:

```chimera
outer: for (row in grid)
{
    for (cell in row)
    {
        if (cell == 0)
        {
            break outer
        }
    }
}
```

`switch` never falls through, so `break` inside a `switch` arm leaves the enclosing loop, not the `switch` (9.5).

### 8.6 `return`

`return value` in a function with a return type, and plain `return` in one that returns nothing. A function with a return type must return a value on every path (CHI0023).

### 8.7 Other statements

`switch` (9), `try` (16.6), `lock` (17.6) and `unsafe` (19.2).

---

## 9. Patterns and `switch` [Decided]

### 9.1 Patterns

| Pattern | Matches | Examples |
|---|---|---|
| Wildcard | anything | `_` |
| Literal | an equal value | `0`, `"low"`, `true`, `'a'` |
| `null` | an optional with no value | `null` |
| Binding | anything, and gives it a name | `other`, `p` |
| Enum case | a case, with patterns for its data | `.Open`, `.Doing(p)`, `Status.Doing(90..=100)` |
| Range **[Proposed]** | a number or `char` in the range | `1..=9`, `'a'..='z'` |
| Tuple **[Proposed]** | a tuple, element by element | `(0, _)`, `(name, age)` |

- Leading-dot cases such as `.Open` work because the subject's type is known.
- Names bound by patterns are immutable.
- **[Proposed]** Data in an enum case pattern can be matched by position (`.Doing(p)`) or by label (`.Doing(progress: p)`).
- **[Proposed]** A trailing `..` matches the fields not written: `.Failed(..)` matches the case whatever its data, and `.Box(width, ..)` or `.Box(label: name, ..)` match some fields and ignore the rest.
- **[Proposed]** When the subject is optional, `null` matches the empty case and other patterns match the unwrapped value. In `switch (todo.assignee)`, an arm `name => ...` binds `name` as a `string`.

### 9.2 `switch` statements and `switch` expressions

`switch` works both as an expression and as a statement. Arms are written `pattern => result` and separated by line breaks.

```chimera
// As an expression: every arm produces a value.
var state := switch (status)
{
    .Open => "not started"
    .Doing(p) when p >= 90 => "almost done"
    .Doing(p) => "{p}% done"
    .Done => "finished"
}

// As a statement: every arm runs code.
switch (command)
{
    "quit" => running = false
    "help" =>
    {
        printHelp()
        printVersion()
    }
    _ => print("unknown command: {command}")
}
```

- A `switch` in expression position (after `=`, `:=`, `return` or `=>`, or as an argument) is an expression. Each arm is an expression or a `throw`, and all arms must produce compatible types.
- A `switch` at the start of a statement is a statement. Each arm is a single statement or a block.
- `when` adds a guard: the arm matches only if its condition is also true.
- **[Proposed]** `or` puts alternative patterns in one arm: `.Low or .Medium => "can wait"`. Every alternative must bind the same names with the same types.
- **[Proposed]** A comma at the end of an arm is accepted, and the formatter removes it.

### 9.3 Exhaustiveness [Decided]

- A `switch` must handle every possible value, both as a statement and as an expression. Missing cases are compile error CHI0009, which lists them.
- Guarded arms don't count toward coverage. A case covered only by guarded arms still needs an unguarded arm or a `_`.
- A `switch` on a type with unlimited values (numbers, strings) needs a `_` arm.
- An arm that can never match, such as one after `_` or a duplicate, is compile error CHI0010.
- On an optional, `null` and a name pattern together cover every value: the name matches whatever isn't `null`.
- To ignore the remaining cases in a statement `switch`, write `_ => { }`.

### 9.4 Line breaks inside `switch` [Proposed]

Inside a `switch` body, a line break ends an arm. Arms often start with a leading-dot pattern (`.Doing(p) => ...`), so the method-chaining rule from 3.2 needs an exception, which the parser applies:

> When the next line starts with `.` and contains `=>` or `when` outside all parentheses and brackets, it starts a new arm. Otherwise it continues the current arm.

```chimera
var label := switch (status)
{
    .Open => tags
        .filter(t => !t.isEmpty)        // continues the arm: its `=>` is inside parentheses
        .join(", ")
    .Doing(p) => "{p}%"                 // a new arm
    .Done => "finished"
}
```

### 9.5 No fall-through [Decided]

An arm never continues into the next one, so arms never end with `break`. Inside a loop, `break` and `continue` in an arm apply to the loop.

---

## 10. Functions and Lambdas

### 10.1 Declaring functions [Decided]

```chimera
function square(myInt: int): int
{
    var result: int = myInt * myInt
    return result
}

function announce(message: string)            // no return type: returns nothing
{
    print(message)
}

function logDone(task: string): void          // `: void` says the same thing explicitly
{
    print("done: {task}")
}

function cube(x: int): int => x * x * x       // expression body
```

- `function` declares standalone functions, at the top level or inside other functions. Methods inside types have no keyword (11.4).
- Parameter types are always written. The return type is written unless the function returns nothing.
- An expression body (`=> expression`) is the same as a block containing `return expression`.

### 10.2 Parameters

- **[Decided]** Parameters are immutable, and may have default values: `numbered: bool = true`.
- **[Proposed]** A parameter named `_` is discarded, and several parameters may be named `_`, as in a lambda `(_, _) => 0` that ignores both of its arguments.
- **[Proposed]** A default is evaluated at every call that doesn't pass that argument.
- **[Proposed]** A `mut` parameter lets the function change the caller's variable. The caller writes `mut` as well, so every place where a value can change stays visible:

```chimera
function addTag(mut todo: Todo, tag: string)
{
    todo.title = "{todo.title} #{tag}"
}

function main()
{
    mut var draft: Todo = { title: "Ship v1.0" }
    addTag(mut draft, "release")
    print(draft.title)
}
```

```text
Ship v1.0 #release
```

- A `mut` argument must be a mutable place: a `mut var`, a field or element of one, or another `mut` parameter. The `mut` arguments of one call can't overlap (CHI0022): the same variable can't be passed twice, nor a variable and one of its fields, nor two places in the same list. Distinct fields of one variable can be passed together, as in `resize(mut box.width, mut box.height)`, and so can a mutating method's own fields. A mutating method changes the value it's called on, so its `mut` arguments can't be part of that value: `counter.bump(mut counter.count)` is rejected. Leaving out `mut` at the call site is CHI0022.
- While a call has an element of a list as a `mut` argument, or as the value a mutating method changes, only that argument may change the list. A function that also changes it by name, itself or through a function it's known to call, can't be given one of its elements (CHI0022): `set(mut items[1])` is rejected when `set` does `items[0] = 5`. Where the compiler can't tell, because the other change goes through a class object, an interface or a stored function, the program checks when the call ends, and traps if the argument's value isn't the one in the list. Reading the list is fine, and so is changing another field of the variable that holds it.

### 10.3 Calls and named arguments [Decided]

```chimera
printAll(pending)
printAll(pending, numbered: false)
printAll(items: pending, numbered: false)
```

- Positional arguments come first, followed by named arguments in any order.
- Each parameter is given at most once. Parameters without defaults are required.
- **[Proposed]** Type arguments are inferred from the arguments or the expected type. A call can also write them, directly before its parentheses: `make<string>()`, `pick<int>(items)`, `Stack<int>()`, `sync.Channel<string>()`. After a name, `<` starts type arguments only when its matching `>` is followed by `(`; otherwise it's "less than", as in C#. The wrong number of type arguments, or type arguments on something that isn't generic, is CHI0033.

### 10.4 Local functions [Proposed]

Functions may be declared inside other functions. They follow the same capture rules as lambdas (10.7). Calls to a local function by its name use its parameter names and default values, like calls to any other function, recursive calls included.

### 10.5 No overloading [Proposed]

Two functions with the same name in the same scope are compile error CHI0032. Use default parameters, named arguments or generics instead.

### 10.6 Functions as values

A function's name can be used as a value of a function type (6.11), as in `todos.map(describeTodo)`.

### 10.7 Lambdas

**[Decided]** `=>` syntax. **[Proposed]** The details.

```chimera
var doubled := numbers.map(n => n * 2)
var total := numbers.reduce(0, (sum, n) => sum + n)
var add := (a: int, b: int): int => a + b
var adults := people.filter(p =>
{
    var age := p.age
    return age >= 18
})
```

- Parameter types are inferred from the expected function type, or written out.
- A block body uses braces on their own lines, like any other scope.
- Lambdas capture variables by value, at the moment the lambda is created. A captured local can be read but not assigned inside the lambda, even if it was declared `mut var` (CHI0002 explains why). This keeps every lambda safe to hand to `spawn`.
- Top-level variables aren't captured; lambdas use them directly.

### 10.8 Errors in signatures [Decided]

A function's errors are inferred unless it declares them with `or`, as in `function parsePriority(text: string): Priority or ParseError`. See 16.4 and 16.5.

---

## 11. Structs [Decided]

### 11.1 Declaring structs

```chimera
struct Todo impl Describable
{
    title: string
    priority: Priority = .Medium
    status: Status = .Open
    assignee: string?

    isDone: bool => status == .Done

    describe(): string
    {
        return "{title} ({priority})"
    }
}
```

- Fields are written `name: Type`, optionally with a default (`= value`). Optional fields default to `null`.
- Fields don't use `var` or `mut`. A field can change exactly when the struct value that contains it can (5.3).
- **[Proposed]** Defaults are evaluated each time a struct is built without that field. They can't refer to other fields.
- **[Proposed]** A struct can't contain itself, directly or through other structs or optionals, because its size would be infinite (CHI0036). A list, map or set of itself is fine, since those store elements on the heap.

### 11.2 Building structs

```chimera
var a := Todo(title: "Write the parser", status: .Doing(95))   // constructor call
var b: Todo = { title: "Pick a logo" }                           // object literal
var c := Todo("Ship v1.0", .High)                                // positional, in field order [Proposed]
```

- Every struct has an automatic constructor with one parameter per field, in declaration order, using the fields' defaults.
- An object literal does the same thing when the expected type is known (7.8).
- There is no `new` keyword. Writing `new` is compile error CHI0039.

### 11.3 Custom constructors [Proposed]

```chimera
struct Temperature
{
    celsius: float

    constructor(celsius: float)
    {
        if (celsius < -273.15)
        {
            throw PhysicsError.BelowAbsoluteZero(celsius: celsius)
        }
        this.celsius = celsius
    }
}
```

- A struct may declare one `constructor`. It replaces the automatic constructor and disables object literals for the type, so every value goes through it.
- Every field without a default must be assigned before the constructor finishes.
- A constructor may throw; its errors are inferred like any function's.
- For other ways to build values, use static functions (11.6).

### 11.4 Methods

- Methods are declared inside the type, without a keyword: `name(parameters): ReturnType` followed by a block or `=> expression`.
- Inside a method, fields are used by name (`title`) or through `this` (`this.title`). `this` is only needed when a parameter or local has the same name.
- **[Proposed]** A method can't change `this` unless it is marked `mut`, and a `mut` method can only be called on a mutable value:

```chimera
struct Counter
{
    value: int = 0

    mut increment()
    {
        value += 1
    }
}

function main()
{
    mut var counter := Counter()
    counter.increment()
    counter.increment()
    print(counter.value)
}
```

```text
2
```

### 11.5 Computed properties

`name: Type => expression` declares a read-only property, computed on every read and used without parentheses (`todo.isDone`). **[Proposed]** A property that needs statements has a block instead, which returns its value:

```chimera
shape: string
{
    if (width == height)
    {
        return "square"
    }
    return width > height ? "wide" : "tall"
}
```

### 11.6 Static members [Proposed]

```chimera
struct Version
{
    major: int
    minor: int

    static var zero: Version = { major: 0, minor: 0 }

    static parse(text: string): Version or VersionError
    {
        // ...
    }
}

var parsed := Version.parse("1.2")
var start: Version = .zero
```

- Static functions are called on the type.
- `static var` follows the rules for top-level variables (4.5). `static mut var` is protected like a top-level `mut var` (17.6).
- With a known expected type, static members can use the leading dot (`.zero`).

### 11.7 Private members [Proposed]

`private` makes a field, method or property usable only in the module that declares its type: in the type's own declaration, its extensions there (13.7), the module's other functions and types, and its test blocks (20). Other modules can't use it, so a module's functions can build values with private fields that its users can't see or set.

### 11.8 Value semantics [Decided]

Assigning, passing or storing a struct copies it, and changing a copy never changes the original:

```chimera
mut var draft := todos[0]
draft.title = "Rewrite the parser"       // todos[0] keeps its old title
```

Copies are cheap: large data such as strings and lists is shared under the hood until one side changes it (copy-on-write, 18.2).

### 11.9 Generated members

**[Decided]** These members are generated at compile time, with no runtime reflection. **[Proposed]** The exact formats.

Every struct and enum automatically gets these members, when all of its fields support them:

| Member | What it does |
|---|---|
| `==` and `!=` | field-by-field equality |
| hashing | lets the value be a map key or set element |
| `toString(): string` | readable text, used by interpolation and `print` |
| `toJson(): string` | compact JSON |
| `static fromJson(text: string): T or JsonError` | parses JSON back into a value, where `T` is the type itself |

Declaring a member with the same name replaces the generated one, for example a custom `toString()`.

`toString()` format:

```text
Todo(title: "Write the parser", priority: Medium, status: Doing(progress: 95), assignee: "Ada")
```

- A string nested inside a value is quoted and escaped. A string printed or interpolated on its own isn't.
- Enum cases print as `Medium` or `Doing(progress: 95)`, lists as `[1, 2, 3]`, maps as `["a": 1]`, tuples as `(1, "a")`, and `null` as `null`.
- Functions, tasks and ranges have no text: printing one, or a struct or enum that has one, is a compile error. Where only the running program can tell, as in an object's field, behind an interface or in generic code, they print as `<function>`, `<task>` and `<range>`.

JSON format:

- Structs become objects with their fields in declaration order, using the field names as they are.
- `null` optionals become `null`.
- An enum with no associated data on any case becomes a string: `"Medium"`.
- An enum where any case has data becomes an object with a `"case"` key, for every case: `{"case":"Doing","progress":95}` and `{"case":"Open"}`.
- Lists and sets become arrays. Maps with `string` keys become objects; other key types are a compile error when `toJson()` is used.
- `toJson()` output contains no spaces or line breaks.

### 11.10 Copying with changes [Proposed]

`todo with { status: .Done }` returns a copy with the listed fields replaced (7.8).

---

## 12. Enums [Decided]

### 12.1 Declaring enums

```chimera
enum Priority
{
    Low
    Medium
    High
}

enum Status
{
    Open
    Doing(progress: int)
    Done
}
```

- Cases are PascalCase, one per line. **[Proposed]** A trailing comma after a case is accepted, and the formatter removes it.
- A case may carry data, written like parameters: `Doing(progress: int)`. **[Proposed]** Every piece of data has a label.
- An enum value is always exactly one of its cases. Unlike C#, an enum is not an integer, so an invalid value such as `(Status)42` can't exist.
- **[Proposed]** An enum may contain itself in a case's data (`Node(left: Tree, right: Tree)`). The compiler stores those cases on the heap automatically (18.2).

### 12.2 Using cases

```chimera
var a := Status.Doing(progress: 40)     // full name, labeled data
var b: Status = .Doing(40)              // leading dot, positional data
var finished := a == .Done
```

### 12.3 Equality and ordering

- `==` compares the case and its data.
- Enums without associated data are ordered by declaration order (`Low < Medium < High`), so they can be compared with `<` and sorted.

### 12.4 Members [Proposed]

Enums can have methods, computed properties and static members, declared after the cases. Inside them, `this` is the enum value.

```chimera
enum Priority
{
    Low
    Medium
    High

    label: string => switch (this)
    {
        .Low => "can wait"
        .Medium => "soon"
        .High => "now"
    }
}
```

The parser tells cases from members by what follows the name: a member has a return type, `=>` or a block, and a case has none of these.

### 12.5 Raw values [Proposed]

An enum without associated data may declare an integer representation, mainly for C interop and file formats:

```chimera
enum ExitCode: int
{
    Success = 0
    Failure = 1
    Usage = 64
}

var code := ExitCode.Usage.rawValue          // 64
var parsed := ExitCode.fromRaw(1)            // ExitCode?: .Failure
```

- Without explicit values, cases count up from 0.
- `fromRaw` returns `null` for numbers that aren't a case, so invalid values still can't exist.

### 12.6 Printing and JSON

See 11.9.

---

## 13. Interfaces and Extensions

### 13.1 Declaring interfaces [Decided]

```chimera
interface Describable
{
    describe(): string
}
```

- An interface lists method signatures without bodies. **[Proposed]** It may also list read-only properties (`name: Type`), which a type satisfies with a field or a computed property.
- **[Proposed]** An interface method may be `mut`. A struct or enum implements it with a `mut` method or a plain one; a class with a plain one, since class methods are never `mut`. A `mut` method can be called on a concrete type or through a generic type parameter, but not through a value of the interface type, which can't change the value it holds.
- Interface names have no `I` prefix.

### 13.2 Implementing interfaces with `impl` [Decided]

```chimera
struct Todo impl Describable, Comparable<Todo>
{
    // ...
}
```

- Structs, enums and classes list the interfaces they implement after `impl`, separated by commas.
- A type must implement every interface member that has no default (CHI0037).
- **[Proposed]** An implementing method has the parameter and return types that the interface declares, and `mut` on the same parameters (CHI0037). An interface's own name in its members means the interface, not the type that implements it: `copy(): Copyable` returns any `Copyable`. For a method that takes or returns the type itself, give the interface a type parameter for it, as `Comparable<T>` has.
- Implementing methods aren't marked in any special way: there's no `override`.

### 13.3 Default implementations [Proposed]

```chimera
interface Describable
{
    describe(): string

    shout(): string => describe().toUpper()
}
```

A method with a body is a default, and implementing types may replace it.

### 13.4 Interfaces as constraints and as types

**[Decided]** Generics are specialized at compile time. **[Proposed]** Interface values.

```chimera
// As a constraint: one compiled copy per type, with direct calls.
function printAll<T impl Describable>(items: T[])
{
    // ...
}

// As a type: holds any implementing value, with calls through a function table.
var mixed: Describable[] = [todo, release]
```

A value that holds a task can't be an interface value (17.3).

### 13.5 Errors in interfaces [Decided]

Errors can't be inferred through an interface, because the implementation isn't known at the call site. An interface method that may fail must declare its errors:

```chimera
interface Store
{
    save(json: string): void or IoError
}
```

Implementations may throw those errors or fewer. Throwing anything else is CHI0013.

### 13.6 Built-in interfaces [Proposed]

| Interface | Meaning | Implemented by |
|---|---|---|
| `Error` | can be thrown (16.2) | types that declare `impl Error` |
| `Comparable<T>` | `compareTo(other: T): int` returns a negative number, zero or a positive number; enables `<`, `>`, `<=`, `>=` and sorting | numbers, `char`, `string`, enums without data, and types that implement it |
| `Equatable` | supports `==` | generated automatically for eligible types (11.9) |
| `Hashable` | can be a map key or set element | generated automatically for eligible types; `float` isn't hashable |
| `Iterator<T>` | `mut next(): T?` gives the next value, or `null` at the end; enables `for` loops (8.4) | types that implement it |

A type's values have one order, which `<`, sorting, constraints and values stored as `Comparable` of the type all use. Numbers, `char` and `string` always have their built-in order, whatever an extension declares. An enum without data is ordered by its cases, unless its body or an extension declares a `compareTo` that takes one other value of the enum and returns `int`; another interface's default doesn't count. Comparing the cases of such an enum with `<`, `>`, `<=` or `>=` calls its `compareTo`, so it isn't a constant (CHI0007). A `compareTo` that doesn't decide the order is an ordinary member, which can still be called by name.

`Equatable` and `Hashable` can be used as generic constraints (`<K impl Hashable>`) but are never written in `impl` lists.

### 13.7 Extensions [Proposed]

An extension adds methods, computed properties and static members to an existing type, including built-in types and types from other modules. It can also add an interface:

```chimera
extension string
{
    isBlank: bool => trim().isEmpty
}

extension int impl Describable
{
    describe(): string => "the number {this}"
}
```

- Extensions can't add stored fields.
- An extension applies in its own module, and also in modules that import it if it is marked `export`.
- If two visible extensions add the same member name to the same type, using that name is a compile error (CHI0032).

---

## 14. Classes [Proposed]

Structs are the default. Classes exist for the rare object that genuinely needs to be shared, such as a node in a tree, a file handle or a connection pool.

### 14.1 Declaring classes

```chimera
class TreeNode
{
    name: string
    mut children: TreeNode[] = []
    weak mut parent: TreeNode?

    addChild(child: TreeNode)
    {
        child.parent = this
        children.push(child)
    }

    path: string => (parent?.path ?? "") + "/" + name
}
```

- A class instance is a reference. Assigning or passing it shares the same object.
- Classes are built with the same constructor and object-literal rules as structs (11.2, 11.3).
- There is no inheritance. Classes can implement interfaces with `impl`.

### 14.2 Changing a class

- A class field can't change unless it is declared `mut`. A `mut` field can be changed through any reference and from any method, so class methods are never marked `mut`.
- A `var` holding a class instance can't be pointed at a different object, but the object's `mut` fields can still change. Mutability stays visible, because it's written on the fields.

### 14.3 Identity and equality

`a === b` is `true` when both refer to the same object. Classes don't get `==`, hashing or `toJson()` automatically in version 1; compare or serialize the fields you care about.

### 14.4 Lifetime and `destructor`

- An instance is freed the moment the last reference to it goes away (reference counting, 18.3).
- A class may declare `destructor()`, which runs at that moment and can't throw. This is how files, sockets and locks release their resources, so there's no `IDisposable` and no `using`.
- Structs can't declare destructors, but they can hold class instances that do.

### 14.5 `weak` references

A `weak` field doesn't keep its object alive, and becomes `null` when the object is freed. It must have an optional class type. Use it for references back to an owner, such as a child's parent, to avoid reference cycles, which reference counting can't free (18.5).

### 14.6 Classes and concurrency

- A plain `class` instance can't be passed to a spawned task, captured by one, or stored in a top-level `mut var` (CHI0017, CHI0035), because two tasks could change it at once. Nor can it get there inside a function or an interface value (17.4).
- A `shared class` can be used from many tasks. Each method call, and each access to a `mut` field from outside, holds the object's own lock, so only one task uses the object at a time. It can have a plain object in a field, which its lock protects as long as nothing else refers to that object.

```chimera
shared class Counter
{
    mut value: int = 0

    increment()
    {
        value += 1
    }
}
```

Calling into another `shared class` object while holding a lock can deadlock if two tasks do it in opposite orders. The runtime detects a complete deadlock and traps (17.7).

### 14.7 Printing

`toString()` is generated as for structs. `weak` fields print as `<weak>`, and an object that is already being printed prints as `<cycle>`.

---

## 15. Generics [Decided]

### 15.1 Type parameters and constraints

```chimera
function largest<T impl Comparable<T>>(items: T[]): T?
{
    mut var best: T? = null
    for (item in items)
    {
        if (best == null || item > best)
        {
            best = item
        }
    }
    return best
}

struct Pair<A, B>
{
    first: A
    second: B
}

enum Tree<T>
{
    Leaf(value: T)
    Node(left: Tree<T>, right: Tree<T>)
}
```

- Type parameters go in `< >` after the name.
- Constraints use `impl`: `<T impl Describable>`. **[Proposed]** Several constraints are joined with `&`: `<T impl Describable & Comparable<T>>`.
- A generic type's fields can rely on its constraints: with `<K impl Hashable>`, a field can be a `Map<K, V>`. The order types are declared in doesn't matter.
- Type arguments are written only in type positions: `Pair<string, int>`, `Map<string, Todo[]>`.

### 15.2 Inference [Proposed]

Type arguments are always inferred, from the arguments or from the expected type, and never written in expressions (10.3):

```chimera
var pair := Pair(first: "Ada", second: 36)      // Pair<string, int>
var nothing: Pair<string, int>? = null
var weights: f32[] = filled(3, 0.5)             // T is f32, so 0.5 is an f32
```

A numeric literal passed where a type argument is still unknown takes its type from the expected result, as literals take the type their context expects (3.6): above, `f32[]` makes `T` an `f32`. Any other argument decides the type argument itself.

### 15.3 Checking [Proposed]

Generic code is checked once against its constraints, not separately for each type it's used with. A generic function can only use what its constraints promise, so errors point at the generic code instead of somewhere deep inside a use of it, unlike C++ templates.

### 15.4 Implementation [Decided]

Each combination of type arguments gets its own compiled copy (monomorphization), so generic code is as fast as hand-written code. Interface-typed values (13.4) are the dynamic alternative.

---

## 16. Errors [Decided]

### 16.1 Errors and traps

| | Errors | Traps |
|---|---|---|
| Used for | expected failures: bad input, missing files, network problems | bugs and impossible states |
| Caused by | `throw` | overflow, division by zero, an out-of-range index, a failed `assert`, `panic(...)`, stack overflow, running out of memory, a detected deadlock |
| Can be caught | yes, with `try`/`catch` | no |
| If nothing handles it | travels up through callers; at `main`, ends the program with exit code 1 | ends the program immediately, with a message and exit code 70 |

### 16.2 Error types

```chimera
enum ParseError impl Error
{
    Empty
    Unknown(text: string)
}

struct HttpError impl Error
{
    status: int
    url: string

    message: string => "request to {url} failed with status {status}"
}
```

- **[Proposed]** Anything thrown must implement the built-in `Error` interface. Enums and structs are typical; classes may implement it too.
- **[Proposed]** `Error` has one property, `message: string`, with a generated default that includes the type name, such as `ParseError.Unknown(text: "soon")`. A type can provide its own, as a property or a field.

### 16.3 Throwing

```chimera
throw ParseError.Empty
throw HttpError(status: 404, url: url)
throw .Unknown(key)          // leading dot: only with an explicit error contract (16.5)
```

### 16.4 Inferred errors [Decided]

By default a function says nothing about errors, and the compiler works out which error types it can produce:

```chimera
function loadConfig(path: string): Config      // can fail with IoError and JsonError (inferred)
{
    var text := fs.read(path)
    return Config.fromJson(text)
}
```

- A function's error set is the errors it throws itself, plus the error sets of everything it calls or awaits, minus what its `catch` clauses handle. The errors of the calls it spawns are always part of it, even inside a `try` (17.5).
- Error sets contain error types, not individual cases. Catching `ParseError` catches all of its cases.
- **Calls are not marked.** There's no `try` before a call. Any call can pass an error up to its caller, and the compiler keeps track.
- Errors can't be inferred through calls whose target isn't known at compile time: interface methods (13.5) and stored function values (6.11). Those must declare their errors, and using one that would throw undeclared errors is CHI0026. A local function (10.4) is always known, so its errors are inferred like any other function's.
- `@extern("C")` functions never throw (19.3).

### 16.5 Explicit error contracts with `or` [Decided]

Writing the errors out turns them into a promise. These are signatures only:

```text
function parsePriority(text: string): Priority or ParseError
function readConfig(path: string): Config or IoError or ParseError
function save(path: string, json: string): void or IoError
function risky(): int or Error
```

- The compiler checks the body: producing an error that isn't listed is CHI0013.
- Callers see exactly the declared errors.
- `or Error` means "can fail with any error".
- With exactly one declared error type, `throw .Case` can use the leading dot.
- Contracts are optional. They are recommended on functions other modules use (anything `export`ed), so that a change in what they can throw is a visible change.

### 16.6 `try`, `catch`, `finally` and `defer` [Decided]

```chimera
try
{
    var config := readConfig("app.cfg")
    start(config)
}
catch (error: ParseError)
{
    print("bad config: {error.message}")
}
catch (error: IoError)
{
    print("can't read config: {error.message}")
}
finally
{
    print("startup finished")
}
```

- `try` is only ever a block. There are no `try` markers on individual calls.
- `catch (name: Type)` handles errors of that type, and `name` holds the error with that type.
- `catch (name: Error)` handles every remaining error, with a binding. A bare `catch` (no parentheses) does the same without a binding. Either one must be the last clause.
- Clauses are checked in order.
- A `catch` for an error type that nothing in the `try` block can throw is compile error CHI0011. A clause that can never run, such as one after a catch-all, is CHI0012.
- Errors that no clause handles keep traveling up.
- **[Proposed]** `finally` runs after the `try` block and any `catch` clause, however they end: normally, through `return`, `break` or `continue`, or with an error. A `try` needs at least one `catch` or a `finally` (CHI0034).
- Variables declared in a `try` block aren't visible in `catch` or `finally`.

**`defer` [Proposed]** runs a statement when the block it's in ends, so cleanup can sit right after what it cleans up:

```chimera
function play(level: string): int
{
    var scene := loadScene(level)
    defer scene.unload()
    defer
    {
        saveProgress(level)
        print("saved")
    }
    return runLevel(scene)       // saves, then unloads, after runLevel returns
}
```

- A deferred statement runs when its enclosing block ends, however it ends: at the end, through `return`, `break` or `continue`, or with an error, which keeps traveling afterwards. It's `finally` for the rest of the block: `defer s` followed by statements `rest` means `try { rest } finally { s }`.
- Several defers in a block run in reverse order, the last one first. A `defer` inside a loop's body runs at the end of each iteration; one inside an `if` runs at the end of that branch.
- Only a `defer` that is reached is registered. It reads variables when it runs, so it sees their latest values, and it can use the names declared before it.
- A `return` value is computed before deferred statements run.
- The deferred statement is a statement or a block, not a declaration. It runs to its end: a `return` in it, or a `break` or `continue` for a loop outside it, is CHI0041. It can't throw, since its error would replace one that may be ending the block; catch errors inside it (CHI0042).
- Deferred statements don't run when a trap or `process.exit` ends the program.

### 16.7 Errors and `main` [Decided]

- An error that escapes `main` ends the program. The runtime prints it to standard error and exits with code 1.
- The compiler reports which error types can escape `main` as note CHI0400, and editors show them on `main`.

**[Proposed]** Runtime message format:

```text
error: ParseError.Unknown(text: "soon")
  thrown at src/main.chi:42:13 in parsePriority
  called from src/main.chi:88:17 in main
```

Debug builds include the location lines. Release builds include at least the first line.

### 16.8 Errors in tasks

See 17.5.

### 16.9 Errors and lambdas [Proposed]

Errors flow through higher-order functions automatically. Every function-typed parameter is implicitly generic over the errors its argument can throw:

```chimera
var levels := inputs.map(text => parsePriority(text))    // this call can fail with ParseError
```

The `map` call can fail with whatever the lambda can fail with, and the enclosing function's inferred set includes it. These errors come in addition to those the function declares with `or`. They stop where the function catches every error around the call; catching only some types doesn't narrow them.

That holds for a parameter the function only calls, or passes on to a function that only calls it. A function that *keeps* one, by storing it, returning it or using it in a closure it stores, may call it after the caller is done, or never. The parameter's type then counts as written, and passing a function that can throw anything it doesn't declare is CHI0026:

```chimera
struct Button
{
    onClick: () => void or SaveError
}

function button(action: () => void or SaveError): Button => Button(action)    // keeps `action`
```

An interface method may do either, depending on the type behind it, so its function parameters count as kept.

Tasks that are passed to a function work the same way (17.5).

### 16.10 Errors as values [Proposed]

To keep an error instead of handling it right away, for example while collecting results from many inputs, use `capture`:

```chimera
var outcome := capture(() => parsePriority(input))     // Outcome<Priority, ParseError>
switch (outcome)
{
    .Success(level) => print("got {level}")
    .Failure(error) => print("failed: {error.message}")
}
```

`Outcome<T, E>` is a standard enum with the cases `Success(value: T)` and `Failure(error: E)`.

### 16.11 Editor support [Decided]

Editors should show each function's inferred error set on hover ("can fail with: ParseError, IoError"), and may underline calls that can fail. That gives back line-by-line visibility without a keyword.

### 16.12 Implementation notes

**[Decided]** Errors are return values, with no stack unwinding. **[Proposed]** The rest.

- There are no exception tables and no unwinding, so `throw` is cheap, and code that doesn't fail pays almost nothing.
- Suggested calling convention: a function with a non-empty error set takes a hidden extra parameter, a pointer to an error slot. On failure it stores a reference-counted error box (a type id plus the payload) in the slot and returns. The caller checks the slot after the call, and branches to the nearest handler: a matching `catch`, a `finally`, or its own error return.
- Error-set inference is a fixed point over the call graph. Process strongly connected components bottom-up, start every set empty, and repeat until nothing changes. Sets only grow and the number of error types is finite, so this always terminates.
- Module interface files record the error set of every exported function, so packages can be compiled separately.

---

## 17. Concurrency [Decided]

### 17.1 `spawn`

`spawn` starts a call running at the same time as the current code, and returns a `Task<T>` immediately:

```chimera
var saving := spawn save(json)           // Task<void>
var fetching := spawn fetchPage(url)     // Task<Page>
```

- There is no `async` keyword. Any function can be spawned, and any function can wait.
- **[Proposed]** `spawn` takes a call expression. For several steps, write a local function (10.4) and spawn that.
- The arguments are evaluated in the current task before the new task starts. They are copied, so the task never sees later changes to them.

### 17.2 `Task<T>` and `await`

- `await task` waits for the task, then produces its result or throws its error (17.5).
- **[Proposed]** A task can be awaited more than once; later awaits produce the same result again.
- Waiting doesn't block the operating-system thread. Other tasks keep running (17.7).

### 17.3 Structured concurrency [Decided]

A task can't outlive the function that started it. Before a function finishes, normally or with an error, it waits for every task it spawned that is still running. A task lets go of what it was given when it finishes, even while its `Task` value is kept, so a connection given to a task closes as soon as the task is done with it.

**[Proposed]** A `Task` value can be kept in local variables, and in the local collections, tuples, structs and enums around them. Those are copied rather than shared, so they stay in the function too. A task, or a value that holds one, can't be returned, stored in a top-level variable or anything else that outlives the function, or captured by a lambda (CHI0018).

```chimera
struct Download
{
    url: string
    task: Task<string>       // fine: a `Download` stays where its task is
}

class Downloader
{
    mut task: Task<string>?  // error CHI0018: an object can be used after the function is done
}
```

Some values can be used after the function that made them is done, or don't show what's in them, so they can't hold a task at all (CHI0018):

- **Objects.** No field of a class can hold a task, whether it's declared with one or gets one through a type argument, as in `Node<Task<int>>` for a class `Node<T>` with a field `value: T`. That goes for `sync.Channel<Task<int>>` too, whose copies share an object.
- **Errors.** Nor can a field of a type that implements `Error`, since an error is thrown out of the function.
- **Interface values.** A type that holds tasks can implement an interface and be used through a constraint, but not as an interface value, which wouldn't show that there's a task in it. An interface's own implementation of a member (13.3) uses `this` as one, so it can't be called on such a type.

A task that a field's default spawns belongs to the function that makes the value. A function that's given a list of tasks as `mut`, or another value that holds some, can move those tasks around in it, but can't put a task it spawned itself there, since the caller still has the value afterwards.

```chimera
mut var tasks: Task<string>[] = []
for (url in urls)
{
    tasks.push(spawn download(url))
}
for (task in tasks)
{
    print(await task)
}
```

A lambda is a function too, so it waits for the tasks it spawns. If it returned one, the task would always be done by then, and calls that look as if they run at the same time would run one after another. So a lambda can't return a task it spawned, or a value that holds one (CHI0018). It can return a task it was given, and it can await its own:

```chimera
var tasks := names.map(name => spawn load(name))           // error CHI0018: use a loop, as above
var texts := names.map(name => await spawn load(name))     // fine: one after another
var small := tasks.filter(task => await task < 10)         // fine: tasks that were given to it
```

A lambda that spawns something and returns a task from one of its local variables counts as returning its own.

### 17.4 What can be sent to a task [Proposed]

Arguments to a spawned call must be sendable: value types made of sendable parts, and `shared class` instances. Plain `class` instances aren't (CHI0017).

The types of functions and interface values don't say what's in them, so the compiler follows each one back to where it was made. A function can be sent if everything it captures can, and an interface value if the type it was made from can:

```chimera
class Visits
{
    mut count: int = 0
}

function serveAll(server: http.Server, handler: (http.Request) => http.Response)
{
    server.serve(handler)
}

function main()
{
    var visits := Visits()
    // error CHI0017: `serve` gives the function to a task for each connection, and so does `serveAll`
    serveAll(http.listen("", 8080), request => http.text("{visits.count}"))
}
```

- A function that sends its parameter to a task, or passes it to a function that does, leaves the check to its callers. The error is reported where the function or the object is written, with the function that sends it.
- A value is followed through local variables, lists and maps, structs, tuples and enums, the results of functions, and calls through an interface.
- It can't be followed out of a field of an object, the result of a task, or the parameter of a function that's itself called through a function value. Such a function or interface value can't be sent.
- A function that sends its parameter can't be used as a function value, since whoever calls it couldn't know.
- The same goes for what's kept in a top-level `mut var`, which every task can use (CHI0035).

What a `shared class` object is given isn't followed, and so neither is what's sent through a channel (14.6).

In a generic function, whether a `T` can be sent depends on the type it's used with, so its copy for a plain class is CHI0017 where the call is spawned (15.3).

### 17.5 Errors in tasks [Proposed]

- An error thrown inside a task is stored in the task, and `await` throws it in the task that waits.
- If a function finishes while a task it spawned has failed and was never awaited, that error is thrown from the function at that point. If several such tasks failed, the one spawned first wins.
- For error-set inference, `await` on a task can produce the spawned function's errors, and so can the function that spawned it (because of the previous rule).
- That holds wherever the `spawn` is. A `try` around it catches what working out the arguments throws, but the call's own errors only where the task is awaited, and one that nobody awaited is thrown after the `try`. So the function counts as throwing the call's errors even if it seems to catch them all:

```chimera
function loadBoth()
{
    try
    {
        var left := spawn load("left")
        var right := spawn load("right")
        show(await left, await right)
    }
    catch (error: LoadError)
    {
        print("can't load")     // if both fail, this is for `left`; the error of `right` leaves `loadBoth`
    }
}
```

- `await spawn load(name)` awaits the task on the spot, so it counts as an ordinary call.
- A function can await a task that it was given, whose errors only its caller knows. As with functions that are passed to be called (16.9), they come out of the call, in addition to the function's own errors:

```chimera
function waitFor(task: Task<int>): int => await task

function report(name: string)
{
    var loading := spawn load(name)
    try
    {
        print(waitFor(loading))
    }
    catch (error: LoadError)       // from `load`, through `waitFor`
    {
        print("can't load {name}")
    }
}
```

- Inside such a function, a `catch` around the `await` can name any error type, since nothing there says which are possible.
- A call through an interface, or of a stored function value, can produce the errors of every task it's given.

### 17.6 Shared top-level variables [Decided]

Top-level `mut var`s, and `static mut var`s, can be used from any task. The compiler protects them automatically:

1. **Each statement is one safe step.** A statement that reads or writes protected variables runs as a single uninterruptible step for those variables. `saveCount += 1` from a hundred tasks always adds up correctly.
2. **Updates that take several statements use `lock`**, borrowed from C#:

```chimera
mut var backupsLeft := 3

function tryBackup(json: string): bool
{
    lock (backupsLeft)
    {
        if (backupsLeft == 0)
        {
            return false
        }
        backupsLeft -= 1
    }
    fs.write(backupFile, json)
    return true
}
```

3. **The compiler warns about missing locks.** If a function reads a protected variable in one statement and writes it in a later one, without both being inside the same `lock`, that's warning CHI0304.
4. **No cost without concurrency.** If a program never uses `spawn`, the protection is compiled away.

**[Proposed]** Further rules:

- `lock (a, b)` locks several variables at once. Only top-level and static `mut var`s can be locked.
- `await` inside a `lock` block, or inside a statement that touches a protected variable, is compile error CHI0019. Holding a lock while waiting would stall every other task that needs it. An assignment's place is part of the statement: `values[await task] = 1` is an error when `values` is protected, and so is `local[await task] = saveCount`.
- A tuple assignment (6.10) is one step from the first use of a protected variable, in its value or in a place, until its last place is assigned. So `(low, high) = (high, low)` needs no `lock`, and `(low, high) = await task` is allowed, because the value is worked out before the lock is taken. If a place contains `await`, the value and each place are steps of their own instead: each is checked for CHI0019 by itself, and a protected variable that one of them reads and a later one changes gets CHI0304.
- Calling a function that can wait (file or network I/O, for example) while holding a lock is warning CHI0303. This includes calls in the place a statement assigns to, as in `values[slow()] = 1`.
- Locks are re-entrant within a task.

**[Proposed]** Reference implementation: a single re-entrant, task-aware lock guards all protected variables. A statement or `lock` block that touches protected variables holds it for its whole duration. With only one lock, two protected variables can never deadlock each other. Later versions may use per-variable locks, or single atomic instructions for variables that are only ever read or written by single operations (never inside `lock`, never read and written in the same statement).

### 17.7 Runtime model [Proposed]

- Tasks are lightweight fibers with their own stacks, scheduled on a pool of operating-system threads. A first implementation may run everything on one thread; programs must behave the same either way.
- Each fiber reserves a large virtual stack (for example 8 MiB) that the operating system only backs with memory as it's used, plus a guard page. Overflowing it is a trap.
- Standard-library I/O suspends the fiber instead of blocking the thread, using epoll, kqueue or IOCP underneath.
- A C function can block its thread. Mark slow C functions with `@blocking` (19.1), and the runtime runs them on a separate thread pool.
- A task needs a thread or a stack only once it runs. When it ends without having waited, the next one can use the same, and a task that awaits one that hasn't started can run it itself. Spawning is therefore cheap, whatever the number of tasks, and programs can't tell the difference.
- If every task is waiting on another one and none can continue, the runtime reports a deadlock and traps.

### 17.8 Channels [Proposed]

The standard library provides `Channel<T>` in `std.sync` for passing values between tasks: `send(value)`, `receive(): T?` (`null` once the channel is closed and empty) and `close()`. Channels are sendable.

- Values arrive in the order they were sent, each at one task. A task that waits for one is woken when it's sent, those that came first before the others, and costs nothing until then. `close()` wakes all of them.
- Sending never waits, and sending on a closed channel is a trap.
- `receive` can wait, so calling it while holding a lock is warning CHI0303 (17.6). When every task waits, for channels or for each other, that's a deadlock (17.7).

---

## 18. Memory Model [Decided]

### 18.1 No garbage collector

Chimera has no tracing garbage collector and no pauses. Memory is freed as soon as it's no longer used, through reference counting and value types.

### 18.2 Values and copy-on-write

- Small values (numbers, small structs, enums and tuples) live directly in variables, fields and stack frames.
- Heap-backed values (strings, lists, maps, sets, and enum cases that contain their own enum) keep their contents in a reference-counted buffer. Copying the value copies a pointer and increments the count.
- Before a buffer is changed, the runtime checks its count. If the buffer is shared, the change happens on a private copy (copy-on-write). This is what makes value semantics cheap.

### 18.3 Classes and reference counting

- Class instances live on the heap with a reference count.
- **[Proposed]** Only objects that may be shared between tasks need atomic count updates. The compiler uses cheaper non-atomic updates where it can prove an object stays within one task.
- **[Proposed]** The compiler removes redundant count updates, such as a retain immediately followed by a release.

### 18.4 Deterministic cleanup

When the last reference to a class instance goes away, its `destructor()` runs immediately. Files close, sockets disconnect and resources are released at a predictable point, with no `IDisposable`, `using` or finalizers.

### 18.5 Reference cycles

Two class instances that refer to each other keep each other alive forever. Break cycles with `weak` (14.5).

**[Proposed]** Debug builds check for leaks when `main` returns: by then every object should be freed (17.3). If some aren't, the program writes a leak report to standard error, without changing its exit code. The report shows each reference cycle as the objects in it, each with its type and where it was created, and the field of each that holds the next; groups cycles that read alike; and lists the objects that cycles keep alive, and those held from outside Chimera code, such as by a C library. `CHIMERA_LEAK_REPORT=0` turns the report off. It isn't made when the program ends through `process.exit` or a trap, or in release builds.

---

## 19. Low-Level Programming and C Interop [Decided]

### 19.1 Attributes

Attributes start with `@` and go on the line before a declaration. They use `@` rather than C#'s `[...]`, so they can never be confused with list literals.

| Attribute | Applies to | Meaning |
|---|---|---|
| `@extern("C")` | functions without a body | the function is implemented in C; `@extern("C", "Name")` uses the C symbol `Name` **[Proposed]** |
| `@packed` | structs | no padding between fields |
| `@export("name")` **[Proposed]** | functions, top-level variables | callable or readable from C under that symbol name |
| `@layout("C")` **[Proposed]** | structs | C-compatible field order and alignment |
| `@align(n)` **[Proposed]** | structs | minimum alignment of `n` bytes |
| `@inline`, `@noinline` **[Proposed]** | functions | inlining hints |
| `@blocking` **[Proposed]** | `@extern` functions | may block its thread, so the runtime calls it on a separate thread pool (17.7) |

### 19.2 `unsafe` blocks and pointers

```chimera
unsafe
{
    var p: u8* = buffer.pointer
    var second := *(p + 1)
}
```

- Pointer types are written `T*`, and `T*?` for pointers that may be null, following the same postfix pattern as `T?` and `T[]`.
- `list.pointer` points at a list's first element. `array.pointer` points at a fixed-size array's first element where the array is stored, in a variable, a field or an element, so C can fill the array in; an array that is only a value, such as a function's result, is copied to a temporary that lasts until the end of the statement.
- These operations are allowed only inside an `unsafe` block (CHI0031): reading or writing through a pointer (`*p`), taking an address (`&x`), pointer arithmetic (`p + n`, counted in elements as in C), converting between pointer types or between pointers and integers with `as`, and calling `@extern` functions.
- Every risky line sits inside an `unsafe` block, so all of them can be found by searching for one word.

### 19.3 Calling C

```chimera
@extern("C")
function puts(text: u8*): i32

function printViaC(message: string)
{
    unsafe
    {
        puts(message.cString)
    }
}
```

- An `@extern("C")` function has no body and uses the C calling convention. There's no wrapper or marshalling layer.
- **[Proposed]** `text.cString` gives a pointer to a NUL-terminated copy of the string that stays valid until the end of the statement.
- `@extern` functions can't throw.
- **[Proposed]** `@extern("C", "InitWindow")` binds the C function `InitWindow`, so the Chimera name can follow the naming conventions (`initWindow`). An `@extern` function whose own name breaks them gets a warning that suggests this form.
- **[Proposed]** Structs marked `@layout("C")` or `@packed` whose fields are C types, or fixed-size arrays of them, can be passed to and returned from C functions by value, in both directions. The compiler follows each platform's C calling convention, so they behave exactly like C `struct` parameters and results.
- **[Proposed]** A package lists the C libraries it calls in its manifest (22.3); a program links the libraries of every package it uses.
- **[Proposed]** A parameter of an `@extern` function can have a function type made of C types, with no `mut` parameters, such as `compare: (u8*, u8*) => i32`. C receives a function pointer with the C calling convention, so C code can call back into Chimera:

```chimera
@extern("C")
function qsort(base: u8*, count: usize, size: usize, compare: (u8*, u8*) => i32)

function compareInts(left: u8*, right: u8*): i32
{
    unsafe
    {
        var a := *(left as i32*)
        var b := *(right as i32*)
        return a < b ? -1 : a > b ? 1 : 0
    }
}

// in unsafe code:
qsort(numbers.pointer as u8*, numbers.length as usize, 4, compareInts)
```

  The argument must be a function, written by name or as a lambda, that captures nothing, because a C function pointer has no room for captured values; C libraries pass context through a user-data pointer instead. A callback can't throw, since C can't handle Chimera errors (CHI0038). C must call it on the thread of the task that passed it, while that task is inside a call to C, as `qsort` or an event loop the task runs does; calling it from a thread that C started isn't supported.

### 19.4 Calling Chimera from C [Proposed]

`@export("name")` gives a function a fixed C symbol name and the C calling convention. Its parameter and return types must be C-compatible (19.6), and no error may escape it: an exported function whose error set isn't empty is compile error CHI0038.

A top-level variable of a C type (19.6) or a fixed-size array of them can be exported too. C declares it `extern` and reads it, or writes it if it's a `mut var`. On Windows an exported variable is also in the executable's table of exports, where graphics drivers look for these two on laptops with two GPUs:

```chimera
// Ask for the discrete GPU rather than the integrated one.
@export("NvOptimusEnablement")
var nvidiaHighPerformance: u32 = 1

@export("AmdPowerXpressRequestHighPerformance")
var amdHighPerformance: i32 = 1
```

### 19.5 Memory layout

- **[Proposed]** By default, the compiler may reorder struct fields to reduce padding.
- **[Proposed]** `@layout("C")` keeps declaration order with C alignment rules. `@packed` removes padding entirely.
- **[Proposed]** `sizeOf(Type)` and `alignOf(Type)` give a type's size and alignment in bytes.

### 19.6 C type mapping [Proposed]

| C | Chimera |
|---|---|
| `int8_t` to `int64_t` | `i8` to `i64` |
| `uint8_t` to `uint64_t` | `u8` to `u64` |
| `char` | `u8` |
| `int` | `i32` on all supported platforms |
| `long`, `unsigned long` | `c.long` and `c.ulong` from `std.c`: 32 bits on Windows, 64 bits on Linux and macOS |
| `wchar_t` | `c.wchar` from `std.c`: `u16` on Windows, `u32` on ARM64 Linux, `i32` elsewhere |
| `size_t`, `ssize_t` | `usize`, `isize` |
| `float`, `double` | `f32`, `f64` |
| `bool` | `bool` |
| `T*` | `T*`, or `T*?` when it may be null, which is stored as a plain pointer, null for `null`, as in C |
| `T**` | `T**`, or `T*?*` when the pointer it points at may be null: `&found` of a `mut var found: T*?` lets C fill `found` in |
| `void` | `void` |
| a struct | a struct marked `@layout("C")` |

`std.c` names each C type: `c.char`, `c.schar`, `c.uchar`, `c.short`, `c.ushort`, `c.int`, `c.uint`, `c.long`, `c.ulong`, `c.longlong`, `c.ulonglong`, `c.size`, `c.ssize`, `c.intptr`, `c.uintptr`, `c.float`, `c.double`, `c.bool` and `c.wchar`. Each is the Chimera type of the size it has on the target a program is built for (`chi build --target`), not a type of its own, so a `c.long` is an `i32` in a Windows build and code that mixes it with fixed sizes may need `as` to build for every target.

### 19.7 Wrapping arithmetic

`&+`, `&-` and `&*` (6.3) are the explicit way to get C-style wraparound, as used in hashes and checksums.

---

## 20. Testing [Decided]

```chimera
test "priorities ignore case and spaces"
{
    assert(parsePriority("  HiGh ") == .High)
}

test "nonsense is rejected"
{
    assertThrows(ParseError.Unknown("soon"), () => parsePriority("soon"))
}
```

- `test "name"` blocks are top-level declarations. They're compiled and run only by `chi test`, never as part of the program.
- A test fails if an assertion fails, an error escapes it, or a trap happens.
- **[Proposed]** Tests can use everything in their own module, including declarations that aren't exported and `private` members.
- **[Proposed]** Each test runs in a fresh process. A trap in one test doesn't stop the others, and top-level variables start from their initial values every time.
- **[Proposed]** Tests run in declaration order. `chi test --filter text` runs only the tests whose names contain `text`.

**[Proposed]** Assertions, which work anywhere but are mostly used in tests:

| Function | Passes when |
|---|---|
| `assert(condition)` | `condition` is `true` |
| `assert(condition, message)` | the same, with a custom failure message |
| `assertEqual(actual, expected)` | the values are `==`; on failure, both are printed |
| `assertThrows(expected, action)` | calling `action` throws an error equal to `expected` |

A failed assertion outside a test is a trap.

**[Proposed]** Output format:

```text
PASS  priorities ignore case and spaces
FAIL  nonsense is rejected
      src/main.chi:120:5: expected ParseError.Unknown(text: "soon"), but nothing was thrown

1 passed, 1 failed
```

`chi test` exits with 0 when every test passes, and 1 otherwise.

---

## 21. Standard Library (Version 1 Outline) [Proposed]

The standard library should stay small and consistent, and be written in Chimera wherever possible, on top of a runtime written in C. Its public functions declare their errors explicitly (16.5).

### 21.1 Always available, with no import

| Name | Description |
|---|---|
| `print(value)` | writes `value.toString()` and a line break to standard output |
| `printError(value)` | the same, to standard error |
| `panic(message: string)` | traps with the message |
| `assert`, `assertEqual`, `assertThrows` | see 20 |
| `capture(action)` | runs `action` and returns an `Outcome<T, E>` (16.10) |
| `sizeOf(Type)`, `alignOf(Type)` | size and alignment in bytes (19.5) |
| `Task<T>`, `Outcome<T, E>` | core types |
| `Error`, `Comparable<T>`, `Equatable`, `Hashable` | core interfaces (13.6) |

`print` writes through the same C `stdout` stream that C code uses, so output from Chimera and from C functions appears in order. **[Proposed]** When standard output is a terminal or a pipe, each printed line is written out at once, so whatever is watching, such as a log viewer, sees it as it happens. When it's a regular file, output is buffered for speed and written out whenever the program waits (for input, the network, a sleep or another task) and when it ends.

### 21.2 Members of built-in types

**Strings:** `length`, `byteLength`, `isEmpty`, `chars()`, `bytes()`, `contains(text)`, `startsWith(text)`, `endsWith(text)`, `indexOf(text): int?`, `slice(from: int, to: int? = null)`, `split(separator: string): string[]`, `replace(old: string, new: string)`, `trim()`, `trimStart()`, `trimEnd()`, `toLower()`, `toUpper()`, `repeat(count: int)`, `padStart(width: int, fill: string = " ")` and `padEnd(width: int, fill: string = " ")` (which repeat `fill` until the string is `width` characters long), and `cString` in `unsafe` code. `string.fromUtf8(bytes: u8[]): string?` reads UTF-8 bytes as text, or gives `null` when they aren't valid UTF-8; `string.fromUtf8Lossy(bytes: u8[]): string` replaces each invalid byte with U+FFFD instead.

**Characters:** `code: int`; `isDigit` (`0` to `9`), `isAsciiLetter`, `isAsciiAlphanumeric`, `isWhitespace` (Unicode's White_Space), `isUpper` and `isLower` (Unicode case); `toUpper()` and `toLower()`, which keep a character whose other case is several characters, such as `ß`; and `char.fromCode(code: int): char?` as a static member.

**Numbers:** `int.parse(text): int?`, `float.parse(text): float?`, `abs()`, `min(other)`, `max(other)`, for floats `format(decimals: int)`, and for integers `format(radix: int)`, which writes the number in base 2 to 36 (`255.format(radix: 16)` is `"ff"`).

**Lists (`T[]`):** `length`, `isEmpty`, `first: T?`, `last: T?`, `get(index): T?`, `slice(from: int, to: int? = null)` (like `list[from..<to]`), `contains(value)`, `indexOf(value): int?`, `find(test): T?`, `findIndex(test): int?`, `any(test)`, `all(test)`, `count(test)`, `filter(test)`, `map(transform)`, `reduce(initial, combine)`, `sortBy(key, descending: bool = false)` (stable), `sorted()` for comparable elements, `reversed()`, `join(separator)` for lists of strings, `sum()` for lists of numbers, `flatten()` for lists of lists, `min(): T?`, `max(): T?`, and `pointer` in `unsafe` code. Mutating: `push(value)`, `append(items)`, `pop(): T?`, `insert(at: int, value)`, `removeAt(index): T`, `clear()`. Lists join with `+` and `+=` (6.8).

**Ranges:** `toList(): int[]` gives a range's integers, and the list methods that don't change the list (`map`, `filter`, `reduce`, `contains`, `any`, `all`, `count`, `find`, `sum`, `min`, `max`, `reversed`, `join`) work on a range through that list: `(1..=6).map(n => n * n)`.

**Maps (`Map<K, V>`):** `length`, `isEmpty`, `map[key]: V?`, `get(key): V?`, `containsKey(key)`, `keys: K[]`, `values: V[]`. Mutating: `map[key] = value`, `remove(key): V?`, `clear()`.

**Sets (`Set<T>`):** `length`, `isEmpty`, `contains(value)`, `union(other)`, `intersection(other)`, `difference(other)`. Mutating: `add(value)`, `remove(value): bool`, `clear()`.

**Fixed-size arrays (`T[N]`):** `length`, `filled(value)` as a static member, indexing, iteration, and `pointer` in `unsafe` code.

### 21.3 Modules

| Module | Contents |
|---|---|
| `std.fs` | `read(path: string): string or IoError`, `write(path: string, text: string): void or IoError`, `append(path: string, text: string): void or IoError`, `exists(path: string): bool`, `delete(path: string): void or IoError`, `open(path: string, mode: FileMode): File or IoError`, and `class File` with `readLine(): string? or IoError` and `write(text: string): void or IoError`; files close in their destructor, `listDirectory(path): string[] or IoError` (sorted names), `isDirectory(path): bool`, `createDirectory(path): void or IoError` (with any missing parents), `deleteDirectory(path, recursive: bool = false): void or IoError` (links inside are removed, never followed), `rename(path, destination)`, `copy(path, destination)`, `size(path): int or IoError`. `read` and `readLine` fail for text that isn't UTF-8; binary files use `readBytes(path): u8[] or IoError`, `writeBytes(path, bytes: u8[]): void or IoError` and `appendBytes(path, bytes: u8[]): void or IoError` |
| `std.io` | `readLine(): string?` and `readBytes(count: int): u8[]` from standard input; `readBytes` waits for all of them, and gives fewer when the input ends. `write(text: string)` and `writeBytes(bytes: u8[])` write to standard output as it is, without a line break |
| `std.time` | `now(): Instant`, `sleep(milliseconds: int)`, `stopwatch(): Stopwatch` (a clock that only moves forward, for timing: `elapsed: Duration`, `seconds: float` to the nanosecond, and `restart()`), `Instant` (milliseconds since 1970 UTC, with `since`, `plus`, `minus`, and `utc`, `local` and `at(offsetMinutes)` for the calendar), `Duration` and `seconds`, `minutes`, `hours` and `days`. `DateTime` is a date and time of day at an offset from UTC, with `instant`, `weekday` (1 for Monday), `dayOfYear`, `isValid`, `iso` (ISO 8601 text), `format(pattern)` (`yyyy`, `MM`, `MMM`, `MMMM`, `dd`, `EEE`, `EEEE`, `HH`, `mm`, `ss`, `SSS`, `Z` and `'quoted text'`), `addingDays(count)` and `addingMonths(count)`; `parseIso(text): DateTime?`, `isLeapYear(year)` and `daysInMonth(year, month)` |
| `std.env` | `get(name: string): string?`, `programPath: string`, `currentDirectory: string`, `os: string` (`"windows"`, `"macos"` or `"linux"`) |
| `std.process` | `exit(code: int)`, which ends the program immediately, without waiting for tasks or running destructors; `run(program: string, arguments: string[] = [], input: string = "", directory: string? = null, environment: Map<string, string?> = [:]): Output or ProcessError`, which runs a program found like a shell finds it, with `input` as its standard input, `directory` as its working directory and this program's environment variables with the changes in `environment` (`null` leaves one out), and returns its `exitCode`, `output` and `errorOutput` once it ends. Other tasks keep running meanwhile. `runAttached(program, arguments = [], directory = null, environment = [:]): int or ProcessError` runs a program with this program's own input, output and errors, as a shell does, and returns its exit code. `start(program, arguments = [], directory = null, errorOutput: ErrorOutput = .Inherit, environment = [:]): Child or ProcessError` returns while the program runs, with pipes to it: a `Child` has `id`, `write(bytes)`, `writeText(text)`, `writeLine(text)`, `closeInput()`, `readLine(): string?` (`null` once it has finished writing), `read(limit = 65536): u8[]`, `readErrorLine()` and `readError(limit)`, `wait(): int` (its exit code), `running(): bool` and `kill()`. `ErrorOutput` sends its error output to this program's (`Inherit`), into its output (`Merge`), to `readErrorLine` (`Capture`) or nowhere (`Discard`). `ProcessError` has the cases `NotFound(program)` and `Failed(program, reason)` |
| `std.http` | `get(url: string): Response or HttpError`, `post(url: string, body: string, contentType: string = "application/json"): Response or HttpError`, and `request(method, url, body = "", headers = [:], timeout = 30, content: u8[] = [])` for any method, where a non-empty `content` is sent as the body instead, for binary data. A `Response` has `status`, `bytes` (the body), `body` (its text, with invalid UTF-8 replaced), `headers` (lowercase names) and `ok`; redirects are followed. `HttpError` has the cases `InvalidUrl(url)`, `CouldNotConnect(url, reason)`, `TimedOut(url)` and `Failed(url, reason)`; an error status such as 404 is a response, not an error. **[Proposed]** As a server: `listen(host, port, certificate = "", key = ""): Server or NetError` (HTTPS with a certificate and key, as `net.listen` takes them), then `server.serve(handler)` answers each `Request` (`method`, decoded `path` and `query`, lowercase `headers`, `body`, `bytes`, `version`, `remoteAddress`) with the `Response` its `(Request) => Response` handler returns, serving each connection in a task of its own and keeping HTTP/1.1 connections open between requests, until `server.close()`. `text(body, status = 200)`, `html` and `json` build responses with their content type; a `Response`'s `body`, `bytes` and `headers` default to empty |
| `std.net` | TCP: `connect(host, port, timeout = 30, tls = false, verify = true): Connection or NetError` and `listen(host, port, certificate = "", key = ""): Listener or NetError` (an empty host listens on every address; port 0 lets the system pick one, given back in `port`). With `certificate` and `key`, PEM text or the paths of PEM files (the key PKCS#8, PKCS#1 or SEC1, without a password), the listener is a TLS server: each accepted connection runs its handshake when it's first read or written, and a certificate or key that can't be used, or that don't match, makes `listen` throw `Tls`. `Listener.accept(): Connection or NetError`. A `Connection` has `remoteAddress`, `read(limit = 65536): u8[]` (empty once the other side has finished), `readAll()`, `readLine(): string?`, `write(bytes)`, `writeText(text)`, `writeLine(text)`, `setTimeout(seconds)`, `finishWriting()` and `close()`. Both are values that can be sent to tasks; copies share the socket, which closes on `close()` or when the last copy goes away, and `close()` ends another task's wait within a quarter of a second. Waiting blocks only the task that waits. With `tls`, the connection is encrypted with TLS (1.2 or 1.3), and the server's certificate must be valid for `host` and issued by an authority the system trusts unless `verify` is false. UDP: `udp(host = "", port = 0): UdpSocket or NetError` binds a socket, whose `port` is the one it got; it has `send(bytes, host, port)`, `sendText(text, host, port)`, `receive(limit = 65536): Datagram` (with `bytes`, `host`, `port` and `text`), `setTimeout(seconds)` and `close()`. `NetError` has the cases `BadAddress(host, reason)`, `CouldNotConnect(host, port, reason)`, `AddressInUse(port)`, `TimedOut`, `Closed`, `Tls(reason)` and `Failed(reason)` |
| `std.path` | Paths as text, with `/` (and on Windows also `\\`) as separators: `join(base, name)`, `joinAll(parts)`, `fileName`, `stem`, `fileExtension` (without the dot), `withExtension(path, extension)`, `parent(path): string?`, `isAbsolute`, `normalize` (which removes `.` and `..` and writes `/`), `absolute` and `relative(path, base): string?`. Drive letters and UNC shares are understood on Windows, where names compare without regard to case |
| `std.regex` | `compile(pattern): Regex or RegexError` (21.4) and `escape(text)`. A `Regex` has `isMatch(text)`, `find(text, start = 0): Match?`, `findAll(text): Match[]`, `fullMatch(text): Match?`, `replace(text, replacement)` and `replaceFirst` (where `$1`, `${1}`, `${name}`, `$0` and `$$` stand for what was matched), `replaceWith(text, change)` and `split(text)`. A `Match` has `text`, `start` and `end` (in characters), `groups: string?[]` from group 1, `group(number)` and `named(name)` |
| `std.hash` | `md5`, `sha1`, `sha256` and `sha512` of `u8[]`, or `digest(algorithm, bytes)`; `hmac(algorithm, key, message)`, `equal(left, right)` (in constant time, for comparing secrets), `crc32(bytes): int` and `fnv1a(bytes): int` |
| `std.encoding` | `hex(bytes): string`, `fromHex(text): u8[]?`, `base64(bytes)`, `base64Url(bytes)` (URL-safe, unpadded) and `fromBase64(text): u8[]?` (either alphabet) |
| `std.compress` | `gzip(bytes, level = 6): u8[]` and `fromGzip(bytes, limit = 1_073_741_824): u8[] or CompressError`, and the same for `zlib` and raw `deflate` (RFC 1952, 1950 and 1951). Level 1 is the fastest and 9 makes the smallest data; any other traps. Decompressing stops with `CompressError.Invalid(reason)` at damaged data, a wrong checksum, or output past `limit` bytes |
| `std.csv` | `parse(text, separator = ","): string[][] or CsvError`, `reader(text, separator = ","): Reader`, whose `next(): string[]? or CsvError` gives one row at a time and whose `line` is where the last one started, `records(text): Map<string, string>[] or CsvError` (keyed by the first row), `format(rows, separator = ",", lineBreak = "\n")`, `formatRecords(header, records)` and `quote(field)`, following RFC 4180. `CsvError` has the cases `UnclosedQuote(line)`, `TextAfterQuote(line)` and `WrongFieldCount(line, expected, found)` |
| `std.args` | `Parser(name, description)` with `flag(long, short, help)`, `option(long, short, help, fallback, valueName)` and `argument(name, help, required = true, many = false)`, each returning a new parser; `parse(arguments): Parsed or ArgsError`, `parseOrExit(arguments): Parsed` and `help(): string`. `Parsed` has `flag(long)`, `count(long)`, `option(long): string?`, `optionValues(long)`, `integer(long): int? or ArgsError`, `argument(name): string?`, `argumentValues(name)` and `positionals`. `ArgsError` has `HelpRequested(help)`, `UnknownOption`, `MissingValue`, `UnexpectedValue`, `MissingArgument`, `UnexpectedArgument` and `InvalidNumber`, and a `message` for people |
| `std.json` | `JsonError`, and `JsonValue`, an enum for JSON of unknown shape |
| `std.math` | `pi`, `e`, `sqrt`, `pow`, `floor`, `ceil`, `round`, `sin`, `cos`, and similar |
| `std.sync` | `Channel<T>` (17.8) |
| `std.random` | `between(low, high): int` (both included), `below(limit): int`, `fraction(): float` (from 0 up to 1), `chance(probability): bool`, `pick(items): T?` and `shuffle(mut items)`, from a generator the operating system seeds; and `Generator(seed: int)`, whose `mut` methods of the same names give the same numbers for the same seed on every platform |
| `std.sqlite` | `open(path): Database or SqliteError` (`":memory:"` for a database in memory) connects to a SQLite database, creating the file. A `Database` has `execute(sql, parameters: Parameter[] = []): int` (rows changed; without parameters, every statement of a script), `query(sql, parameters = []): Row[]`, `first(sql, parameters = []): Row?`, `lastInsertId`, `transaction(work: () => void or SqliteError)` and `close()`. `Parameter` is implemented by `int`, `float`, `string`, `bool` (1 or 0) and `Value` (`Null`, `Integer`, `Real`, `Text`, `Blob`). A `Row` has `columns`, `values`, `declaredTypes`, typed reads by column name (`integer`, `real`, `text`, `blob`, `boolean`, `value`) and `json`, a JSON object for `Type.fromJson`, with `true` and `false` for columns declared `BOOLEAN`. `SqliteError` has the cases `CannotOpen(path, reason)`, `Constraint(reason)`, `Busy`, `Closed` and `Failed(reason)`. `version` is SQLite's |
| `std.c` | C's types with the target's sizes (`c.int`, `c.long`, `c.size`, `c.wchar` and the others in 19.6), declarations for the C standard library's common functions (`strlen`, `memcpy`, `malloc`, `strtol`, `getenv` and more), and `stringAt`, `stringAtLossy` and `bytesAt` to copy C strings and bytes into Chimera values; calling any of it needs `unsafe` |

`IoError` and `HttpError` are standard error types with cases for common failures (not found, permission denied, timed out, and so on).

### 21.4 Regular expressions [Proposed]

`std.regex` takes time in proportion to the length of the text for any pattern, so a pattern from a user can't make a program hang. In exchange it has no backreferences and no lookaround, like RE2 and Go. Of several ways to match, it prefers the earliest alternative and, for repeats, the longest (or with `?` after the repeat, the shortest), as Perl does.

| Syntax | Matches |
|---|---|
| `x` | the character `x`; `\` before any punctuation matches it literally |
| `.` | any character except `\n` (any character at all with the `s` flag) |
| `[abc]`, `[a-z]`, `[^abc]` | one character in, or with `^` not in, the set |
| `\d`, `\w`, `\s` | an ASCII digit, word character (`[0-9A-Za-z_]`) or space; `\D`, `\W`, `\S` match anything else |
| `\n`, `\r`, `\t`, `\xHH`, `\u{H...}` | a line break, carriage return, tab, or character by its code |
| `^`, `$` | the start or end of the text, or of a line with the `m` flag |
| `\A`, `\z`, `\b`, `\B` | the start or end of the text, a word boundary, not a word boundary |
| `xy`, `x\|y` | `x` then `y`; `x` or `y` |
| `x*`, `x+`, `x?`, `x{n}`, `x{n,}`, `x{n,m}` | repeats (up to 1000); `*?`, `+?`, `??` and `{n,m}?` prefer fewer |
| `(x)`, `(?<name>x)`, `(?:x)` | a group that captures, one with a name, one that doesn't |
| `(?i)`, `(?m)`, `(?s)`, `(?i:x)` | flags for the rest of the group or for `x`: `i` ignores case, `m` makes `^` and `$` match at lines, `s` lets `.` match `\n` |

Positions count characters, as strings do. Patterns are easiest to write as one-line raw strings (3.6), which have no escapes and no interpolation: `regex.compile("""(?<year>\d{4})-(?<month>\d{2})""")`. In an ordinary string, a backslash must be doubled and a brace escaped, as in `"\\d\{4\}"`.

---

## 22. Tooling and Formatting

### 22.1 The `chi` command

**[Decided]** One tool does everything. **[Proposed]** The subcommands.

| Command | What it does |
|---|---|
| `chi new <name>` | creates a package |
| `chi build` | compiles, in debug mode by default, where a rebuild compiles only the modules that changed; `--release` for an optimized build; `--target <RID>` builds for another system (`linux-x64`, `linux-arm64`, `win-x64`, `win-arm64`, or `wasi-wasm` for a WebAssembly module) with LLVM's linker and that target's kit, from any machine |
| `chi run [-- args]` | builds and runs the program |
| `chi test [--filter text]` | builds and runs the tests |
| `chi check` | type-checks without generating code, `test` blocks included |
| `chi fmt` | formats every file in the canonical style |
| `chi doc` | generates Markdown documentation from `///` comments; `chi doc --std` documents the standard library |
| `chi add <package>` | adds a dependency: `--path` for a local package, `--git <url>` with `--tag`, `--branch` or `--rev` for one in a git repository |
| `chi update` | moves git dependencies to the newest commits of their branches and tags, in `chimera.lock` |
| `chi lsp` | runs a language server for editors (22.5) |
| `chi doctor` | shows where `chi` finds clang, LLVM and its runtime, on Windows whether clang finds Visual Studio's C libraries, and which target kits it has |

**[Proposed]** A target kit is what linking for one target needs, so `--target` works without the target's C library, SDK or Visual Studio: the runtime compiled for the target, the program's entry point (glibc's `__libc_start_main` on Linux; on Windows, an entry point with the thread-local storage directory and stack probe that Microsoft's static C runtime would provide), and stand-ins for the system libraries holding only their symbols' names, versions and sizes (glibc's `libc.so.6`, `libm.so.6` and dynamic loader; import libraries for `ucrtbase.dll` and the system DLLs). Linux programs then use the glibc of the machine they run on, and Windows programs the Universal C Runtime of Windows 10 and later. A kit records a hash of the runtime's interface, and `chi` refuses a kit whose runtime differs from its own.

### 22.2 Package layout [Proposed]

```text
my_app/
  chimera.toml
  src/
    main.chi
    models/
      todo.chi
```

### 22.3 Manifest [Proposed]

```toml
[package]
name = "my_app"
version = "0.1.0"
edition = "2026"

[dependencies]
```

Editions let later versions of Chimera fix mistakes without breaking existing code: each package states the edition it was written for, and packages of different editions work together.

**[Proposed]** A dependency is a local package or a package in a git repository:

```toml
[dependencies]
greeter = { path = "../greeter" }
json5 = { git = "https://github.com/someone/json5-chi", tag = "v1.2.0" }
nightly = { git = "https://github.com/someone/tools", branch = "main" }
pinned = { git = "https://github.com/someone/other", rev = "4f1c2e9" }
```

A git dependency names at most one of `tag`, `branch` and `rev` (a commit), or none for the repository's default branch, whose root holds the package's `chimera.toml`. The first build fetches it with the `git` program and records the commit it found in `chimera.lock` beside the application's manifest; later builds use that commit, so they don't change when the repository does, until `chi update` looks again. Commit `chimera.lock` with the application. Fetched packages are kept by commit in `~/.chimera/packages`, or the directory `CHIMERA_PACKAGES` names, and a build that finds everything there needs no network. A library's own `chimera.lock` is ignored: the application's decides.

**[Proposed]** `[native]` lists the C libraries a package calls (19.3), with the linker's names for them and the directories that hold them, relative to the manifest. `[native.windows]`, `[native.linux]` and `[native.macos]` add to it on one operating system; they can also list macOS `frameworks`, and on Windows choose `subsystem = "windows"` for a program without a console (only in the application's own manifest) and `c-runtime = "dynamic"` for libraries built for the DLL C runtime. A program that has `library-paths` looks for shared libraries next to itself when it starts, on every operating system:

```toml
[native]
libraries = ["raylib"]
library-paths = ["vendor/raylib/lib"]

[native.windows]
libraries = ["opengl32", "gdi32", "winmm", "user32", "shell32"]
c-runtime = "dynamic"

[native.linux]
libraries = ["GL", "m", "pthread", "dl", "rt", "X11"]

[native.macos]
frameworks = ["CoreVideo", "IOKit", "Cocoa", "GLUT", "OpenGL"]
```

### 22.4 Canonical formatting

**[Decided]** Braces on their own lines. **[Proposed]** Everything else.

`chi fmt` has no options; there is exactly one style:

- Braces that open a scope go on their own line (8.1). An empty block may be written `{ }`.
- Four spaces per indentation level, never tabs.
- No semicolons at the ends of lines.
- Lines of up to 100 characters. A longer line puts the items of its outermost bracketed list on lines of their own; **[Proposed]** a longer expression without a list breaks after an operator, or before a `.` in a method chain.
- Trailing commas in multi-line lists, object literals, argument lists and parameter lists.
- One blank line between top-level declarations. Imports come first, sorted.
- One space around binary operators and after commas. No space before `(` in calls and declarations. One space after `if`, `for`, `while`, `switch`, `catch` and `lock`.
- Attributes on their own line.

### 22.5 Editor support [Proposed]

A language server (LSP) should provide inferred types as inlay hints for `:=` declarations, inferred error sets on hover (16.11), go to definition, find references, rename, format on save, and every diagnostic together with its quick fix.

**[Proposed]** `chi lsp` speaks the Language Server Protocol on standard input and output. It checks a package whenever one of its files changes, using the editor's unsaved text, and reports its diagnostics; it shows a name's type, signature and `///` comment on hover, goes to definitions (including into a read-only copy of `std`), completes members after `.`, module members, names in scope and keywords, formats documents with `chi fmt`'s rules, and lists declarations for an outline, finds references (including argument labels and names inside string interpolations), renames a name declared in the package everywhere it's used, refusing a new name that would stop the package compiling, and shows parameter hints while a call is typed. Inlay hints and quick fixes come later.

**[Proposed]** Debug builds describe every local variable and parameter to debuggers (DWARF, or CodeView on Windows), under Chimera's type names: structs, tuples, optionals and arrays by their parts, enums by case name, classes through their reference, and strings, lists, maps and sets as runtime objects that the formatters in `editors/vscode/debug` show as text, elements and lengths. The VS Code extension adds a `chimera` launch type that builds with `chi build` and runs a native debugger with those formatters.

---

## 23. Implementation Guide [Proposed]

This section describes how to build Chimera. It is guidance for implementers rather than part of the language, so everything here is **[Proposed]**.

### 23.1 Architecture

```text
.chi files
   |
   v
Lexer --> Parser --> AST (every node keeps its source span)
                      |
                      v
         Name resolution: modules, imports, scopes
                      |
                      v
         Type checking and inference (bidirectional)
                      |
                      v
         Checks: mutability, exhaustiveness, optionals and narrowing,
         error-set inference, concurrency (sendability, task escape,
         protected globals), unsafe operations
                      |
                      v
         Lowering to Chimera IR (CHIR): explicit copies, retains and
         releases, copy-on-write checks, error returns, monomorphized generics
                      |
                      v
         CHIR optimizations (reference-count elimination and others)
                      |
                      v
         LLVM IR --> LLVM optimizer --> object file --> linker (+ runtime library)
```

### 23.2 Decisions to confirm before starting

The owner must confirm these (they're also in Appendix D):

| Decision | Recommendation |
|---|---|
| Language of the first compiler | C# (.NET 8 or later) with LLVMSharp, which wraps the LLVM C API. The owner reads C# fluently, and the C API covers everything a front end needs: building IR, running optimization passes, emitting object files and debug information. Alternatives: C++ with LLVM's native API, or Rust with `inkwell`. The compiler can be rewritten in Chimera later. |
| LLVM version | Pin one major version supported by the chosen bindings, and upgrade deliberately. |
| Linking | Version 1 may link through `clang` or `lld`. Later, call LLD directly. |
| Runtime language | C11, plus a little assembly per platform for switching between fibers. |
| First platform | Linux x86-64, then macOS on arm64, then Windows x64. WebAssembly later. |

### 23.3 Lexer and parser

- Write the lexer and a recursive-descent parser by hand, with precedence climbing (Pratt parsing) for expressions. Every token and node keeps its source span.
- **String interpolation:** the lexer produces a sequence of string pieces and embedded expression token streams. It tracks brace depth and nested string literals.
- **Line breaks:** the lexer emits a NEWLINE token per line break, collapsing blank lines. The parser decides whether a NEWLINE ends a statement, following 3.2 and 9.4. It needs one line of lookahead for the `.` continuation rule and the switch-arm rule.
- **Braces:** `{` at the start of a statement opens a block, `{` in expression position opens an object literal, and `{` right after `=>` opens a block (7.8).
- **Generics:** in an expression, `<` after a name starts type arguments only when the matching `>` is followed by `(` (10.3); otherwise it's "less than".
- **Enum bodies:** a name followed by a return type, `=>` or a block is a member; anything else is a case (12.4).
- **Error recovery:** resynchronize at statement and declaration boundaries, so one mistake doesn't hide the rest.
- **Habits from other languages:** recognize them and give targeted messages: `let` and `const` (CHI0004), `func`, `fn` and `def` (CHI0005), `var x = 0` (CHI0001), `new` (CHI0039), `if (x = 1)` (CHI0029), and `throws` or a `try` in front of a call (CHI0040).

### 23.4 Semantic analysis

- **Name resolution:** collect every top-level declaration of every module first, so declaration order doesn't matter and module cycles work.
- **Types:** bidirectional checking. Expected types flow into object literals, leading-dot members, lambdas, empty collections and numeric literals.
- **Exhaustiveness:** use a standard pattern-matrix algorithm, and report missing cases with concrete examples.
- **Optionals and narrowing:** a flow-sensitive analysis on the control-flow graph.
- **Mutability:** track whether every place (variable, field path, element) is mutable; check `mut` methods, `mut` parameters and `mut` at call sites.
- **Error sets:** see 16.12.
- **Concurrency:** check sendability (17.4), task escape (17.3) and `await` inside locks (17.6). Record, for every statement, which protected variables it touches, and emit CHI0303 and CHI0304.
- **Top-level initializers:** evaluate them with a small constant evaluator at compile time; reject function calls and cycles.

### 23.5 Lowering and CHIR

- CHIR is a typed control-flow-graph IR with explicit operations for copying values, retaining and releasing references, copy-on-write uniqueness checks, error-slot checks, spawning tasks and taking the global lock.
- Generics are monomorphized during lowering, with one cached instance per combination of type arguments.
- Reference-count elimination runs on CHIR, where ownership is still visible, before LLVM IR is generated.

### 23.6 LLVM code generation

| Chimera | LLVM representation |
|---|---|
| `bool` | `i1` in registers, `i8` in memory |
| `int`, `iN`, `uN` | `i64`, `iN` (signedness is in the operations, not the type) |
| `float`, `f32` | `double`, `float` |
| `char` | `i32` |
| `string` | pointer to a reference-counted buffer `{refcount, byteLength, charLength, bytes}`; literals point at immortal static buffers |
| `T[]` | pointer to a buffer `{refcount, length, capacity, elements}`; an empty list points at a shared immortal empty buffer, which keeps the null pointer free to mean `null` |
| struct | an LLVM struct, with field order per 19.5 |
| enum without data | the smallest integer type that fits its cases |
| enum with data | `{tag, payload}`, where the payload is sized and aligned for the largest case |
| `T?` | `{i1, T}`, or a null pointer when `T` is pointer-like (class instances, strings, lists) |
| class instance | pointer to `{refcount, type info, fields}` |
| interface value | `{pointer to boxed data, pointer to function table}` |
| `Task<T>` | pointer to a runtime task object |

- A struct, tuple, fixed-size array or optional of more than 128 bytes is never an LLVM value of its own, since LLVM would take it apart wherever it's used. It stays in memory: a function gets the address of such an argument and only reads it there, and it stores such a result at an address that its caller gives it. Copies are made where the language needs them, and calls to and from C still follow C's conventions (19.6).
- Overflow checks use LLVM's `llvm.sadd.with.overflow` family of intrinsics. Wrapping operators use plain `add`, `sub` and `mul`.
- Checked conversions, bounds checks and division checks branch to a cold call that traps.
- Internal functions may use LLVM's `fastcc` calling convention. `@extern` and `@export` functions use the C calling convention.
- Emit debug information (DWARF or CodeView) from the start, at least line tables.
- Symbol names: `chi.<module path>.<name>`, with type arguments appended for generic instances, for example `chi.std.list.map<Todo,string>`.

### 23.7 Runtime library

The runtime is written in C (23.2) and linked into every program:

| Component | Responsibilities |
|---|---|
| Startup | the C `main` symbol: initialize the runtime, run Chimera's `main` as the first task, flush output, exit with the right code (4.7) |
| Memory | allocation (small objects from free lists kept per size class, larger ones with `malloc`), atomic and non-atomic reference counting, copy-on-write helpers; release builds inline the common paths of reference counting and list access |
| Strings and collections | buffers for strings, lists, maps and sets; UTF-8 handling |
| Formatting | `toString()` for built-in types, including shortest round-trip float formatting (for example, the Ryu algorithm) |
| Errors and traps | error boxes, printing uncaught errors (16.7), the trap handler (message, stack trace in debug builds, exit code 70) |
| Tasks | fibers, context switching, the scheduler, I/O integration, deadlock detection |
| Protected globals | the task-aware, re-entrant global lock (17.6) |
| Tests | running each test in its own process and reporting results (20) |

### 23.8 Diagnostics

Format:

```text
src/main.chi:4:5: error CHI0002: `count` can't be changed because it was declared with `var`
    4 |     count = 1
      |     ^^^^^
  help: declare it as `mut var count := 0` if it needs to change
```

- The first line has the location, severity, code and message. Then comes the source line with a marker, then one or more `help:` lines with concrete fixes.
- Editors receive the same information, plus fixes they can apply automatically.
- Messages use plain words, name the thing involved, and never blame the user.

Codes CHI0001 to CHI0099 are errors, CHI0300 to CHI0399 are warnings, and CHI0400 and above are notes. Every diagnostic below is required:

| Code | Situation | Help should suggest |
|---|---|---|
| CHI0001 | `var x = value` with no type and no `:=` | `var x := value` |
| CHI0002 | assigning to something declared with `var`, a parameter, a loop variable or a captured variable | `mut var`, or explain why it can't change |
| CHI0003 | a mutating operation (`push`, a `mut` method) on an immutable value | `mut var` |
| CHI0004 | `let` or `const` | `var` for values that don't change, `mut var` for ones that do |
| CHI0005 | `func`, `fn` or `def` | `function` |
| CHI0006 | an executable statement at the top level | move it into `main` |
| CHI0007 | a top-level initializer that isn't a compile-time constant | assign it inside `main`, starting from `null` |
| CHI0008 | a missing or duplicate `main` in an executable | where `main` should go |
| CHI0009 | a non-exhaustive `switch` | the missing cases |
| CHI0010 | a `switch` arm that can never match | remove it |
| CHI0011 | a `catch` for an error that nothing in the `try` block can throw | the error types that can actually happen |
| CHI0012 | a `catch` clause that can never run | remove or reorder it |
| CHI0013 | a function throws an error its contract or interface doesn't list | add it to the contract, or catch it |
| CHI0014 | an optional used as if it weren't optional | `?.`, `??`, or a `!= null` check |
| CHI0015 | a condition that isn't a `bool` | an explicit comparison, such as `!items.isEmpty` |
| CHI0016 | `===` or `!==` on values | `==` |
| CHI0017 | a value that isn't sendable passed to or captured by a task | `shared class`, or a copy as a struct |
| CHI0018 | a `Task` that would outlive its function, or that a lambda spawned and returns | `await` it before returning, or spawn the calls in a loop |
| CHI0019 | `await` inside a `lock`, or in a statement that touches a protected variable | move the `await` out |
| CHI0020 | `+` between a string and a non-string | interpolation |
| CHI0021 | an implicit conversion that could lose information | `as` |
| CHI0022 | a `mut` parameter called without `mut` at the call site, or a `mut` argument that can also be changed another way during the call | add `mut`, or change the value only through the argument |
| CHI0023 | a function with a return type that can end without returning | add a `return` |
| CHI0024 | building a struct without a required field | the missing fields |
| CHI0025 | an expression statement whose value isn't used | assign it, or remove it |
| CHI0026 | an interface method or stored function value whose errors aren't declared | add `or ErrorType` to its type |
| CHI0027 | a leading-dot member without an expected type | the full name, such as `Priority.High` |
| CHI0028 | an object literal right after `=>` | wrap it in parentheses |
| CHI0029 | assignment used as a condition or expression | `==`, or a separate statement |
| CHI0030 | a local variable or parameter that shadows another one | a different name |
| CHI0031 | an `unsafe` operation outside an `unsafe` block | wrap it in `unsafe` |
| CHI0032 | a duplicate declaration, including a second function with the same name | rename it; use default parameters instead of overloading |
| CHI0033 | type arguments that don't fit the generic function or type | write one type for each type parameter |
| CHI0034 | `try` without `catch` or `finally` | add one |
| CHI0035 | a plain class instance stored in a top-level `mut var`, also inside a function or an interface value | `shared class` |
| CHI0036 | a struct that contains itself | a list, an enum, or a class reference |
| CHI0037 | a type that is missing members of an interface it implements | the missing members |
| CHI0038 | an `@export` function that can throw | catch the errors inside it |
| CHI0039 | `new` | remove it: `Todo(...)` or an object literal |
| CHI0040 | `throws` in a signature, or `try` in front of a call | errors are inferred; use `or ErrorType` to spell them out, and `try` only as a block |
| CHI0041 | a `return`, or a `break` or `continue` out of deferred code | decide before `defer`; deferred code runs to its end |
| CHI0042 | deferred code that can throw | catch the error inside the deferred code |
| CHI0300 | (warning) a name that breaks the naming conventions | the conventional name |
| CHI0301 | (warning) an unused import | remove it |
| CHI0302 | (warning) an unused variable | remove it, or name it `_` |
| CHI0303 | (warning) a protected variable's lock held across a call that can wait | split the statement |
| CHI0304 | (warning) an update of a protected variable split across statements outside `lock` | wrap them in `lock (name)` |
| CHI0400 | (note) the error types that can escape `main` | catch them, or accept that they end the program |

### 23.9 Testing the implementation

- **Golden run tests:** a `.chi` program plus its exact expected standard output and exit code. Start with every complete program in this document.
- **Compile-fail tests:** a `.chi` file plus the exact expected diagnostics (code, line, column, message). Start with Appendix B.9.
- **Unit tests** for the lexer, the parser and every analysis pass.
- **Fuzzing** for the lexer and parser: they must never crash, only report errors.
- Every bug fix adds a test.

### 23.10 Milestones

| # | Milestone | Done when |
|---|---|---|
| M0 | Repository, build and test harness | golden and compile-fail runners work on a trivial case |
| M1 | Lexer and parser | every code block in this document parses, and an AST printer round-trips them |
| M2 | Core checking | types, `var`/`mut var`, functions, structs, enums, `switch` exhaustiveness and optionals, with their diagnostics |
| M3 | First native programs | B.1 and B.2 compile through LLVM and match their output on Linux x86-64 |
| M4 | Strings, collections, copy-on-write, `toString()` | B.3 and B.4 match; value-semantics tests pass |
| M5 | Errors | inference, `or` contracts, `try`/`catch`/`finally`, uncaught errors; B.5 matches |
| M6 | Interfaces, generics and extensions | monomorphization and interface values; the tour (2) compiles apart from concurrency |
| M7 | Tests and tools | `chi test`, `chi fmt`, `chi check`; the tour's tests pass |
| M8 | Concurrency | fibers, `spawn`, `await`, structured waiting, protected globals and `lock`; the tour and B.6 match |
| M9 | Classes and low-level features | classes, `weak`, `destructor`, `shared class`, `unsafe`, `@extern`, layout attributes; B.7 and B.8 match |
| M10 | Standard library and packages | the modules in 21.3, `chi add`, `chi doc` |
| M11 | Editor support | the language server from 22.5 |

### 23.11 Suggested repository layout

```text
chimera/
  docs/
    chimera-spec.md       this document
  selfhost/               the compiler, in Chimera
  runtime/                the C runtime
  std/                    the standard library, in Chimera
  tests/
    run/                  programs with expected output
    compile-fail/         programs with expected diagnostics
    spec/                 examples extracted from this document
  tools/                  formatter, language server
```

---

## Appendix A. Grammar [Proposed]

This grammar uses EBNF: `{ x }` means zero or more, `[ x ]` means optional, `|` separates alternatives, and quoted text is literal. `NEWLINE` is a line break that ends a statement under the rules of 3.2 and 9.4; `;` may be used wherever `NEWLINE` is. Precedence and associativity follow 7.1. Rules about where constructs are allowed (for example, `&x` only in `unsafe` code) are semantic checks, not grammar.

### A.1 Files and declarations

```text
file            = { import end } { topLevel end } EOF ;
end             = NEWLINE | ";" ;

import          = "import" modulePath [ "as" IDENT ]
                | "import" "{" IDENT { "," IDENT } [ "," ] "}" "from" modulePath ;
modulePath      = IDENT { "." IDENT } ;

topLevel        = { attribute } [ "export" ] declaration
                | test ;
declaration     = varDecl | function | struct | class | enum | interface | extension ;
attribute       = "@" IDENT [ "(" literal { "," literal } ")" ] NEWLINE ;
test            = "test" STRING block ;

varDecl         = [ "mut" ] "var" ( IDENT | tupleBinding ) varInit ;
varInit         = ":" type [ "=" expr ]
                | ":=" expr ;
tupleBinding    = "(" IDENT { "," IDENT } ")" ;

function        = "function" IDENT [ typeParams ] "(" [ params ] ")"
                  [ ":" returnType ] [ body ] ;               (* no body only with @extern *)
returnType      = type { "or" type } ;                        (* value type, then error types *)
params          = param { "," param } [ "," ] ;
param           = [ "mut" ] IDENT ":" type [ "=" expr ] ;
body            = block | "=>" expr ;
typeParams      = "<" typeParam { "," typeParam } ">" ;
typeParam       = IDENT [ "impl" type { "&" type } ] ;

struct          = "struct" IDENT [ typeParams ] [ "impl" typeList ] "{" { member end } "}" ;
class           = [ "shared" ] "class" IDENT [ typeParams ] [ "impl" typeList ]
                  "{" { member end } "}" ;
member          = { attribute } [ "private" ] [ "static" ] memberBody ;
memberBody      = field | property | method | constructor | destructor | varDecl ;
field           = [ "weak" ] [ "mut" ] IDENT ":" type [ "=" expr ] ;   (* `mut` only in classes *)
property        = IDENT ":" type "=>" expr ;
method          = [ "mut" ] IDENT [ typeParams ] "(" [ params ] ")" [ ":" returnType ] body ;
constructor     = "constructor" "(" [ params ] ")" block ;
destructor      = "destructor" "(" ")" block ;

enum            = "enum" IDENT [ typeParams ] [ ":" type ] [ "impl" typeList ]
                  "{" { enumCase [ "," ] end } { member end } "}" ;
enumCase        = IDENT [ "(" caseField { "," caseField } ")" ] [ "=" expr ] ;
caseField       = IDENT ":" type ;

interface       = "interface" IDENT [ typeParams ] "{" { interfaceItem end } "}" ;
interfaceItem   = IDENT [ typeParams ] "(" [ params ] ")" [ ":" returnType ] [ body ]
                | IDENT ":" type ;

extension       = "extension" type [ "impl" typeList ] "{" { member end } "}" ;
```

### A.2 Types

```text
typeList        = type { "," type } ;
type            = baseType { typeSuffix } ;
baseType        = typePath [ "<" type { "," type } ">" ]
                | "(" [ tupleItem { "," tupleItem } ] ")" [ "=>" returnType ]   (* tuple or function *)
                | "void" ;
typePath        = IDENT { "." IDENT } ;
tupleItem       = [ IDENT ":" ] type ;
typeSuffix      = "?" | "[" "]" | "[" INT "]" | "*" ;
```

A parenthesized type followed by `=>` is a function type; otherwise it is a tuple type, which needs at least two elements.

### A.3 Statements

```text
block           = "{" { statement end } "}" ;
statement       = varDecl
                | function                                     (* local function *)
                | assignment
                | expr                                         (* call, await, spawn or throw: 7.15 *)
                | if | while | doWhile | for | switch
                | try | lock | unsafe | defer
                | "return" [ expr ]
                | "break" [ IDENT ]
                | "continue" [ IDENT ]
                | IDENT ":" ( for | while | doWhile )          (* labeled loop *)
                | block ;

assignment      = place assignOp expr
                | "(" ( place | "_" ) { "," ( place | "_" ) } ")" "=" expr ;   (* tuple assignment, 6.10 *)
place           = postfixExpr | "*" unaryExpr ;
assignOp        = "=" | "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^="
                | "<<=" | ">>=" | "??=" ;

if              = "if" "(" expr ")" block { "else" "if" "(" expr ")" block } [ "else" block ] ;
while           = "while" "(" expr ")" block ;
doWhile         = "do" block "while" "(" expr ")" ;
for             = "for" "(" pattern [ "," IDENT ] "in" expr ")" block ;

switch          = "switch" "(" expr ")" "{" { arm [ "," ] end } "}" ;
arm             = pattern { "or" pattern } [ "when" expr ] "=>" armBody ;
armBody         = expr | block | statement ;                   (* blocks and statements only in statement switches *)

try             = "try" block { catch } [ "finally" block ] ;
catch           = "catch" [ "(" IDENT ":" type ")" ] block ;
lock            = "lock" "(" IDENT { "," IDENT } ")" block ;
unsafe          = "unsafe" block ;
defer           = "defer" ( block | statement ) ;            (* not a declaration: 16.6 *)
```

### A.4 Expressions

```text
expr            = lambda | conditional ;
lambda          = lambdaParams [ ":" type ] "=>" ( expr | block ) ;
lambdaParams    = IDENT | "(" [ lambdaParam { "," lambdaParam } ] ")" ;
lambdaParam     = IDENT [ ":" type ] ;

conditional     = coalesce [ "?" expr ":" expr ] ;
coalesce        = orExpr [ "??" ( coalesce | "throw" expr ) ] ;
orExpr          = andExpr { "||" andExpr } ;
andExpr         = equality { "&&" equality } ;
equality        = comparison [ ( "==" | "!=" | "===" | "!==" ) comparison ] ;
comparison      = range [ ( "<" | ">" | "<=" | ">=" ) range | "is" pattern ] ;
range           = bitOr [ ( "..<" | "..=" ) bitOr ] ;
bitOr           = bitXor { "|" bitXor } ;
bitXor          = bitAnd { "^" bitAnd } ;
bitAnd          = shift { "&" shift } ;
shift           = additive { ( "<<" | ">>" ) additive } ;
additive        = multiplicative { ( "+" | "-" | "&+" | "&-" ) multiplicative } ;
multiplicative  = cast { ( "*" | "/" | "%" | "&*" ) cast } ;
cast            = unaryExpr { "as" type } ;
unaryExpr       = ( "!" | "-" | "~" | "await" | "spawn" | "&" | "*" ) unaryExpr
                | postfixExpr ;
postfixExpr     = primary { "(" [ args ] ")"
                          | "[" expr "]"
                          | "." IDENT
                          | "?." IDENT
                          | "with" objectLiteral } ;
args            = arg { "," arg } [ "," ] ;
arg             = [ "mut" ] [ IDENT ":" ] expr ;

primary         = literal | IDENT | "this" | "null"
                | "(" expr ")"
                | tupleLiteral | listLiteral | mapLiteral | objectLiteral
                | "." IDENT                                    (* leading-dot member *)
                | switch
                | "throw" expr ;                               (* only where 7.14 allows *)
tupleLiteral    = "(" tupleItem "," tupleItem { "," tupleItem } [ "," ] ")" ;
tupleItem       = [ IDENT ":" ] expr ;
listLiteral     = "[" [ expr { "," expr } [ "," ] ] "]" ;
mapLiteral      = "[" ":" "]"
                | "[" expr ":" expr { "," expr ":" expr } [ "," ] "]" ;
objectLiteral   = "{" [ fieldInit { "," fieldInit } [ "," ] ] "}" ;
fieldInit       = IDENT [ ":" expr ] ;
literal         = INT | FLOAT | CHAR | STRING | RAWSTRING | "true" | "false" ;
```

### A.5 Patterns

```text
pattern         = "_"
                | literal
                | "null"
                | IDENT                                        (* binding *)
                | [ typePath ] "." IDENT [ "(" casePatterns ")" ]
                | "(" pattern "," pattern { "," pattern } ")"   (* tuple *)
                | literal ( "..<" | "..=" ) literal ;          (* range *)
casePatterns    = ".." | casePattern { "," casePattern } [ "," ".." ] ;
casePattern     = [ IDENT ":" ] pattern ;
```

### A.6 Lexical tokens

```text
IDENT           = letter { letter | digit } ;                  (* letter = A-Z, a-z or _ *)
INT             = decimal | "0x" hexDigits | "0b" binDigits | "0o" octDigits ;  (* `_` allowed between digits *)
FLOAT           = digits "." digits [ exponent ] | digits exponent ;
exponent        = ( "e" | "E" ) [ "+" | "-" ] digits ;
CHAR            = "'" ( character | escape ) "'" ;
STRING          = '"' { character | escape | "{" expr "}" } '"' ;
RAWSTRING       = '"""' NEWLINE { line } indentation '"""' ;
escape          = "\\" ( "\\" | '"' | "'" | "{" | "}" | "n" | "r" | "t" | "0" | "u{" hexDigits "}" ) ;
```

---

## Appendix B. Example Programs

Every program in this appendix is a golden test (see "How to use this document"). The tour in section 2 is the largest example; these cover the rest of the language.

### B.1 Hello, world

```chimera
function main()
{
    print("Hello, world!")
}
```

```text
Hello, world!
```

### B.2 Variables and functions

```chimera
var greeting := "Hello"

function square(myInt: int): int
{
    var result: int = myInt * myInt
    return result
}

function cube(myInt: int): int => myInt * myInt * myInt

function announce(message: string)
{
    print("{greeting}! {message}")
}

function logDone(task: string): void
{
    print("Something was done: {task}")
}

function main()
{
    var myInt: int = 4
    var inferred := 4
    mut var total := 0

    total = total + square(myInt)
    total += cube(inferred)

    announce("total is {total}")
    logDone("math")
}
```

```text
Hello! total is 80
Something was done: math
```

### B.3 Structs and optionals

```chimera
struct Contact
{
    name: string
    email: string?
    phone: string?
}

function bestWayToReach(contact: Contact): string
{
    if (contact.email != null)
    {
        return "email {contact.email}"
    }
    var phone := contact.phone?.trim() ?? "(none)"
    return "phone {phone}"
}

function main()
{
    var ada: Contact = { name: "Ada", email: "ada@example.com" }
    var bob := Contact(name: "Bob", phone: " 555-0100 ")
    var cy := Contact(name: "Cy")

    for (person in [ada, bob, cy])
    {
        print("{person.name}: {bestWayToReach(person)}")
    }

    mut var nickname: string?
    nickname ??= "Captain"
    var shown := nickname ?? "none"
    print("nickname: {shown}")
}
```

```text
Ada: email ada@example.com
Bob: phone 555-0100
Cy: phone (none)
nickname: Captain
```

### B.4 Enums, patterns and `switch`

```chimera
enum Shape
{
    Circle(radius: float)
    Rectangle(width: float, height: float)
    Point
}

function area(shape: Shape): float => switch (shape)
{
    .Circle(r) => 3.14159 * r * r
    .Rectangle(w, h) => w * h
    .Point => 0.0
}

function sizeName(count: int): string => switch (count)
{
    0 => "none"
    1..=9 => "a few"
    10..<100 => "dozens"
    _ => "lots"
}

function main()
{
    var shapes: Shape[] = [.Circle(radius: 1.0), .Rectangle(width: 2.0, height: 3.5), .Point]
    for (shape in shapes)
    {
        print("area: {area(shape)}")
    }

    var big := shapes.filter(s => area(s) > 5.0)
    print("big shapes: {big.length} ({sizeName(big.length)})")

    if (shapes[0] is .Circle(radius) && radius < 2.0)
    {
        print("the first shape is a small circle")
    }

    print(shapes[1])
}
```

```text
area: 3.14159
area: 7.0
area: 0.0
big shapes: 1 (a few)
the first shape is a small circle
Rectangle(width: 2.0, height: 3.5)
```

### B.5 Errors

```chimera
enum ConfigError impl Error
{
    Missing(key: string)
    Invalid(key: string, value: string)
}

struct Config
{
    port: int
    name: string
}

function readSetting(lines: string[], key: string): string or ConfigError
{
    for (line in lines)
    {
        if (line.startsWith("{key}="))
        {
            return line.slice(from: key.length + 1)
        }
    }
    throw .Missing(key)
}

function parseConfig(text: string): Config
{
    var lines := text.split("\n")
    var portText := readSetting(lines, "port")
    var port := int.parse(portText) ?? throw ConfigError.Invalid(key: "port", value: portText)
    var name := readSetting(lines, "name")
    return { port, name }
}

function main()
{
    var inputs := ["port=8080\nname=demo", "port=eighty\nname=demo", "name=demo"]
    for (text in inputs)
    {
        try
        {
            var config := parseConfig(text)
            print("{config.name} listens on port {config.port}")
        }
        catch (error: ConfigError)
        {
            var reason := switch (error)
            {
                .Missing(key) => "missing '{key}'"
                .Invalid(key, value) => "'{value}' isn't a valid {key}"
            }
            print("config problem: {reason}")
        }
        finally
        {
            print("checked one config")
        }
    }
}
```

```text
demo listens on port 8080
checked one config
config problem: 'eighty' isn't a valid port
checked one config
config problem: missing 'port'
checked one config
```

`readSetting` declares its errors, so `throw .Missing(key)` can use the leading dot. `parseConfig` declares nothing; the compiler infers `ConfigError`.

### B.6 Concurrency

```chimera
import std.time

mut var finished := 0

function work(id: int, delay: int): string
{
    time.sleep(milliseconds: delay)
    finished += 1
    return "task {id} done"
}

function main()
{
    mut var tasks: Task<string>[] = []
    for (id in 1..=3)
    {
        tasks.push(spawn work(id, delay: 100 * (4 - id)))
    }

    for (task in tasks)
    {
        print(await task)
    }
    print("finished: {finished}")
}
```

```text
task 1 done
task 2 done
task 3 done
finished: 3
```

The tasks finish in reverse order, but they are awaited in the order they were started, so the output is always the same.

### B.7 Classes

```chimera
class TreeNode
{
    name: string
    mut children: TreeNode[] = []
    weak mut parent: TreeNode?

    addChild(child: TreeNode)
    {
        child.parent = this
        children.push(child)
    }

    path: string => (parent?.path ?? "") + "/" + name
}

shared class Counter
{
    mut value: int = 0

    increment()
    {
        value += 1
    }
}

class Connection
{
    name: string

    destructor()
    {
        print("closing {name}")
    }
}

function useConnection()
{
    var connection := Connection(name: "db")
    print("using {connection.name}")
}

function main()
{
    var root := TreeNode(name: "root")
    var docs := TreeNode(name: "docs")
    root.addChild(docs)
    print(docs.path)
    print(docs.parent === root)

    var counter := Counter()
    mut var tasks: Task<void>[] = []
    for (_ in 0..<100)
    {
        tasks.push(spawn counter.increment())
    }
    for (task in tasks)
    {
        await task
    }
    print(counter.value)

    useConnection()
    print("after")
}
```

```text
/root/docs
true
100
using db
closing db
after
```

### B.8 Low-level code and C interop

```chimera
@packed
struct PacketHeader
{
    version: u8
    flags: u8
    length: u16
}

@extern("C")
function puts(text: u8*): i32

function fnv1a(bytes: u8[]): u32
{
    mut var hash: u32 = 2166136261
    for (b in bytes)
    {
        hash = (hash ^ b) &* 16777619
    }
    return hash
}

function main()
{
    var header: PacketHeader = { version: 1, flags: 0b0000_0001, length: 512 }
    print("header: {sizeOf(PacketHeader)} bytes, version {header.version}")

    var hash := fnv1a("hello".bytes())
    print("hash: {hash}")

    unsafe
    {
        puts("printed by C".cString)
    }
}
```

```text
header: 4 bytes, version 1
hash: 1335831723
printed by C
```

### B.9 Compile errors

Each file below is compiled on its own as `main.chi`, and must produce exactly the diagnostic shown. Files without a `main` are compiled as library modules, so they don't also report CHI0008.

**B.9.1 Changing a `var`**

```chimera
function main()
{
    var count := 0
    count = 1
}
```

```text
main.chi:4:5: error CHI0002: `count` can't be changed because it was declared with `var`
    4 |     count = 1
      |     ^^^^^
  help: declare it as `mut var count := 0` if it needs to change
```

**B.9.2 `var` without a type or `:=`**

```chimera
function main()
{
    var total = 0
}
```

```text
main.chi:3:15: error CHI0001: a `var` needs either a type or `:=`
    3 |     var total = 0
      |               ^
  help: write `var total := 0` to let the compiler infer the type, or `var total: int = 0`
```

**B.9.3 `let` from another language**

```chimera
function main()
{
    let total = 0
}
```

```text
main.chi:3:5: error CHI0004: Chimera doesn't use `let`
    3 |     let total = 0
      |     ^^^
  help: use `var total := 0` for a value that doesn't change, or `mut var total := 0` for one that does
```

**B.9.4 Changing a list declared with `var`**

```chimera
function main()
{
    var names: string[] = ["Ada"]
    names.push("Grace")
}
```

```text
main.chi:4:5: error CHI0003: `names` can't be changed because it was declared with `var`
    4 |     names.push("Grace")
      |     ^^^^^
  help: declare it as `mut var names: string[] = ["Ada"]` to add items
```

**B.9.5 Code outside `main`**

```chimera
print("starting")

function main()
{
    print("running")
}
```

```text
main.chi:1:1: error CHI0006: code can't run outside a function
    1 | print("starting")
      | ^^^^^^^^^^^^^^^^^
  help: move this line into `main`; nothing runs before `main` starts
```

**B.9.6 A `switch` that misses a case**

```chimera
enum Status
{
    Open
    Doing(progress: int)
    Done
}

function label(status: Status): string => switch (status)
{
    .Open => "open"
    .Done => "done"
}
```

```text
main.chi:8:43: error CHI0009: this `switch` doesn't handle every `Status`
    8 | function label(status: Status): string => switch (status)
      |                                           ^^^^^^
  help: add an arm for `.Doing(progress)`, or `_` for everything else
```

**B.9.7 Using an optional without checking it**

```chimera
function shout(name: string?): string
{
    return name.toUpper()
}
```

```text
main.chi:3:12: error CHI0014: `name` might be `null`
    3 |     return name.toUpper()
      |            ^^^^
  help: use `name?.toUpper() ?? ""`, or check `if (name != null)` first
```

**B.9.8 Catching an error that can't happen**

```chimera
enum ParseError impl Error
{
    Empty
}

function add(a: int, b: int): int => a + b

function main()
{
    try
    {
        print(add(1, 2))
    }
    catch (error: ParseError)
    {
        print("never happens")
    }
}
```

```text
main.chi:14:5: error CHI0011: nothing in this `try` block can throw `ParseError`
   14 |     catch (error: ParseError)
      |     ^^^^^
  help: remove this `catch`; the code in the `try` block can't fail
```

**B.9.9 An update split across statements**

```chimera
mut var seatsLeft := 10

function reserve(): bool
{
    if (seatsLeft == 0)
    {
        return false
    }
    seatsLeft -= 1
    return true
}
```

```text
main.chi:9:5: warning CHI0304: `seatsLeft` is checked on line 5 and changed on line 9, and another task could change it in between
    9 |     seatsLeft -= 1
      |     ^^^^^^^^^
  help: put both inside `lock (seatsLeft)`
```

---

## Appendix C. Decision Log

These decisions were made with the language owner. They are **[Decided]**, and the rejected alternatives shouldn't be reintroduced without the owner's approval.

| Topic | Decision | Rejected alternatives |
|---|---|---|
| Name | Chimera; source files use `.chi`; the tool is `chi` | Clef, Overt, Klar, Crisp |
| Compilation | Native code through LLVM | a virtual machine or JIT |
| Overall look | C#'s structure with TypeScript's simplicity | Rust-style syntax (`fn`, `impl X for Y` blocks, `match`, `::`, `\|x\|` closures); Python-, Ruby- and F#-style syntaxes |
| Functions | `function` for standalone functions; methods inside types have no keyword | `func`, `fn`, `fun`, `def` |
| Return types | `: Type` after the parameters; leaving it off means "returns nothing"; `: void` is allowed | `->` |
| Variables | `var` is immutable, `mut var` is mutable | `const`/`let` (confusing), `let`/`var`, `val`/`var` |
| Declarations | `name: Type = value`, or `name := value` to infer the type | C#'s type-first declarations |
| Interfaces | `struct Todo impl A, B`; constraints `<T impl A>` | `is`; `:` (reads like a type annotation) |
| Braces | Scope braces on their own lines | braces at the end of the line |
| Strings | `{expression}` interpolation in every string | C#'s `$"..."`, JavaScript's backtick templates |
| Enums and `switch` | Enums with data; `.Case` shorthand; exhaustive `switch` with `=>` arms and `when` guards; no fall-through | C#'s integer enums, repeating `Status.Done`, fall-through with `break` |
| Values | Structs are copied; `T?` with a single `null`; no truthiness; `==` compares values; no `new` | shared mutable objects by default; `null` plus `undefined`; `===` for equality |
| Errors | `try` is only a block; typed `catch (error: Type)` and bare `catch`; errors inferred by default; optional `or ErrorType` contracts; errors are return values, not stack unwinding | the `throws` keyword, `try` in front of each call, unchecked exceptions |
| Entry point | Exactly one `main`; nothing at the top level runs; top-level values are compile-time constants | top-level script code, as in JavaScript and C# 9 |
| Shared globals | Top-level `mut var` allowed, protected per statement, with `lock` and warnings | forbidding mutable top-level variables |
| Concurrency | `spawn` and `await` with no `async`; tasks can't outlive their function | `async`/`await` function coloring |
| Memory | Reference counting and value types, no garbage collector, deterministic cleanup | a tracing garbage collector, `IDisposable`/`using` |
| Generics and metadata | Specialized per type at compile time; no runtime reflection; equality, printing and JSON generated at compile time | reified or erased generics, reflection |
| Low level | `int` and `float` are 64-bit; sized types; `@extern("C")`, `@packed`, `unsafe`, `T*`; wrapping operators `&+`, `&-`, `&*` | |
| Naming | PascalCase types and enum cases, camelCase everything else | C#'s PascalCase methods |
| Other | Named arguments as `name: value`; object literals checked against the declared type; `for (item, i in items)`; `lock` from C#; `///` doc comments in Markdown; built-in `test` blocks; one `chi` tool; no inheritance | XML doc comments, separate test frameworks |

---

## Appendix D. Open Questions

These are **[Proposed]** answers that the owner hasn't confirmed yet. Implement them as written until they're confirmed or changed, and add new questions here instead of guessing silently.

| # | Question | Current proposal | Section |
|---|---|---|---|
| 1 | Should semicolons be optional or required? | Optional; the formatter removes them | 3.2 |
| 2 | Which language should the first compiler be written in? | C# with LLVMSharp | 23.2 |
| 3 | LLVM version, linker and first platform | Pinned version, link through `clang`/`lld`, Linux x86-64 first | 23.2 |
| 4 | How should classes work? | `mut` fields, `weak`, `destructor`, `shared class` for use across tasks | 14 |
| 5 | Custom constructors | One `constructor` per type; it replaces the automatic one and disables object literals | 11.3 |
| 6 | Static members, `private` and extensions | As specified | 11.6, 11.7, 13.7 |
| 7 | Overloading | No function or operator overloading in version 1 | 1.3, 10.5 |
| 8 | Shadowing | Locals can't shadow other locals or parameters | 5.5 |
| 9 | What lambdas capture | Values, at creation; captured locals are read-only | 10.7 |
| 10 | Range syntax | `..<` and `..=`, with no bare `..` | 8.4 |
| 11 | Map, set and tuple syntax | `["a": 1]`, `[:]`, sets from list literals, `(a, b)` | 6.9, 6.10 |
| 12 | Exit codes | 0, the returned `int`, 1 for an uncaught error, 70 for a trap | 4.7 |
| 13 | `main(args)` and `main(): int` | Allowed | 4.6 |
| 14 | Must thrown values implement `Error`? | Yes | 16.2 |
| 15 | `finally`, `?? throw`, `capture` and `Outcome` | Included | 7.4, 16.6, 16.10 |
| 16 | Should exported functions be required to declare their errors? | Recommended, not required | 16.5 |
| 17 | Explicit type arguments in expressions | Allowed directly before a call's parentheses, with C#'s rule for telling them from "less than" (revised from "not allowed" once `sync.Channel<int>()` proved clearer than annotating the variable) | 10.3 |
| 18 | `spawn` forms and repeated `await` | Calls only; awaiting again returns the same result | 17.1, 17.2 |
| 19 | How protected globals are implemented | One re-entrant, task-aware lock for all of them | 17.6 |
| 20 | Numeric conversions, overflow and shift rules | As specified | 6.3 to 6.5 |
| 21 | String length and indexing | `length` counts characters; no `text[i]` | 6.6 |
| 22 | Formats for `toString()`, floats and JSON | As specified | 6.4, 11.9 |
| 23 | Package manifest and editions | `chimera.toml` with an `edition` field | 22.3 |
| 24 | Test runner behavior and output | One process per test, output as shown | 20 |
| 25 | Should naming conventions be checked? | Warning CHI0300 | 3.4 |
| 26 | `++` and `--` | Not included | 5.4 |
| 27 | Enum raw values | `enum ExitCode: int` with `rawValue` and `fromRaw` | 12.5 |
| 28 | The attribute set | As listed | 19.1 |
| 29 | Object literal shorthand and `with` | Included | 7.8, 11.10 |
| 30 | A `decimal` type for money | Not in version 1 | |
| 31 | Task cancellation | Not in version 1 | 1.3 |
| 32 | Concrete M0 build toolchain and CI targets | C# on .NET 10; LLVMSharp.Interop 20.1.2 with LLVM major 20 (Windows release 20.1.8); Clang linking and a C11 runtime; native Debug/Release builds and tests on Windows and Linux, each on x64 and ARM64, and on macOS on ARM64, as requested by the owner. Intel Macs were dropped in December 2026: Homebrew no longer builds LLVM for them, and GitHub removes their runners in 2027. `--target osx-x64 --emit-object` still writes objects for them. Since version 0.7.0 `chi` is written in Chimera and each one is built by the last release, so neither building nor testing it needs .NET. The C# compiler was removed once the tests no longer compared the two | 23.2, 23.10 |
| 33 | CLI compatibility and diagnostics during implementation | Source-file arguments, `-o`, and `--emit-object --target <RID>` remain available alongside manifest-based commands; CHI0098 reports recognized features not implemented yet, and CHI0099 reports lexical/syntax errors, invalid literals or semantic rules without a dedicated code. README.md describes the implemented subset | 22.1, 23.8, 23.10 |
| 34 | Dependency sources and manifest syntax | The owner confirmed local path dependencies first. `[dependencies] alias = { path = "../package" }` (or an equivalent TOML subtable) binds `alias`; paths are relative to the containing manifest. `import alias.module` selects that dependency's `src/module.chi`; `import alias` selects its `src/main.chi`. An exact module in the current package takes precedence over a dependency prefix. Canonical package directories are loaded once, including cyclic dependency graphs. Git sources are supported with `tag`, `branch` or `rev`, locked in the application's `chimera.lock` and fetched with the `git` program into a cache kept by commit; a registry and multiple editions follow later | 4.1, 4.2, 22.3 |
| 35 | Package test order, capture and timeout | Modules are ordered by ordinal source path, then tests run in declaration order. Only the root package's tests run. Each test runs in a fresh process, with captured output printed on failure; each has a 60-second timeout adjustable with `chi test --timeout seconds`. A timeout fails that test and later tests continue | 20, 22.1 |
| 36 | Scope of parameter defaults and function value calls | Defaults run in the callee, in parameter order, after explicit arguments have been evaluated in source order; they can read earlier parameters, globals and captured values. `mut` parameters cannot have defaults. Function types carry parameter types without names/defaults, so calls through stored function values use positional arguments and provide every parameter | 7.2, 10.2, 10.3 |
| 37 | Unicode casing and parsing/formatting boundaries | Default locale-independent full casing uses pinned Unicode 15.0.0 data, including expansions and final sigma. Numeric `parse` is provided on `int` and `float`, consumes the whole text except surrounding ASCII whitespace, returns null for invalid/out-of-range input and uses the C locale; sized conversions use `as`. `float.format(decimals)` accepts 0–100 decimal places, using the platform's C fixed-point formatter | 6.4, 6.6, 21.2 |
| 38 | When a place is found | Evaluate what the target place needs (its indexes, keys and objects) before the right side or the other arguments, and find the place itself after them, so a write reaches the list or map they leave, whether they changed it, grew it or replaced it. A place in an optional that became `null` meanwhile traps. While a function runs, the list one of its `mut` arguments is an element of is kept alive as it was when the call started, so changing that list by another name changes a copy. The compiler refuses calls it can tell do that, by following the calls between functions, and the others compare the lists when the call ends (10.2) | 5.4, 7.2 |
| 39 | Discard bindings | `_` remains unreadable and can discard an initialized local or a tuple element, consistent with diagnostic CHI0302. It does not bind a name in the local scope | 3.4, 5.2, 6.10, 23.8 |
| 40 | Parenthesizing a function type before a suffix | Permit a function type inside one extra pair of parentheses, for example `(() => int or ParseError)[]`, so list/optional suffixes apply to the function value rather than its return type. A tuple still needs at least two elements | 6.10, 6.11, Appendix A.2 |
| 41 | Task runtime model | A runtime baton lets only one task execute Chimera code at a time; a task passes it on only when it waits (`await`, a lock, `sleep`, blocking I/O). A spawned task starts when its spawner next waits, and only then gets an operating-system thread, with an 8 MiB reserved stack. A thread whose task ended runs the next one that hasn't started, and a task awaiting one that hasn't started may run it on its own stack while that is mostly unused, so only tasks that wait midway keep a thread each. This is the single-threaded schedule that 17.7 permits, so statements are atomic, reference counts are non-atomic, and protected globals and `shared class` locks are still taken so waits inside them block other tasks | 17.6, 17.7, 18.3 |
| 42 | `fromJson` details | Members may appear in any order; unknown members are skipped; a missing optional field is `null`; a missing field with a default takes it when the default can't fail; an enum with data is read from an object with a `"case"` member anywhere in it. A failure throws `std.json.JsonError.Invalid(reason)`, whose `message` is `invalid JSON: <reason>` | 11.9, 21.3 |
| 43 | Interface defaults and interface values | A default member is compiled once with `this` as an interface value; a type that doesn't replace it calls it through a boxed copy. Defaults of generic interfaces must be implemented by each type. Interface values support members and `toString()`, not `==` | 13.3, 13.4 |
| 44 | Extension scope | Extensions can't target generic instances such as `Pair<int, int>`. An interface added by an extension is part of the type wherever the type is used | 13.7 |
| 45 | Shared class locking | A `shared class` object's lock is held for each method call (re-entrant within a task). Reading or writing a `mut` field from outside a method doesn't take it, because under note 41 a single access is already one step | 14.6 |
| 46 | Standard library scope | Implemented: `std.fs` (with `class File`, `FileMode`, `IoError` cases `NotFound`, `PermissionDenied`, `AlreadyExists`, `Failed(path, reason)`), `std.io`, `std.time` (`Instant` and `Duration` in milliseconds, `Instant.since`), `std.env`, `std.process` (with `run`, note 59, and `start`, note 77), `std.math`, `std.json` (`JsonValue`, `parse`, `format`), `std.sync` (`Channel<T>`; copies share one queue) and `std.random` (note 60) and `std.http` (note 64), `std.c`, whose C types the compiler sizes for the target being built, and `std.sqlite` (note 79) | 21.3 |
| 47 | Layout attributes | `@packed` removes padding; `@layout("C")` is accepted because fields always keep declaration order; `@align(n)` is validated (a power of two up to 4096) but doesn't change alignment yet. Unknown attributes are errors | 19.1, 19.5 |
| 48 | `chi fmt` scope | Formats only source that compiles, keeps comments and raw strings as written, and refuses to write a file whose tokens would change. A code line longer than 100 characters breaks, in this order of preference: after the `=>` of a declaration whose head fits; after the `&&`, `||` or `??` of a chain at the top of the line or in an `if` or `while` condition, packing as much as fits on each line; before each call of a method chain; and otherwise by putting the items of its outermost bracketed list on lines of their own, with trailing commas. A list already laid out that way is kept, and a long line with none of these stays as it is | 22.4 |
| 49 | Comparing optionals with `null` | `x == null` and `x != null` are allowed for every optional, including optionals of classes and of values without equality; they only test presence | 7.3, 7.4 |
| 50 | Object literal after `=>` in a function body | As for lambdas (7.8), `function f(): T => { field: value }` is CHI0028, on one line or several; write `=> ({ field: value })` | 7.8, 10.1 |
| 51 | Generic limits | Local functions can't be generic. Generic types can't declare `static var`s. Polymorphic recursion that creates ever larger types is reported, after 5000 specializations or once the type arguments of one have more than 200 parts | 10.4, 11.6, 15.4 |
| 52 | Printing maps, sets and classes | An empty map prints `[:]`; sets print like lists; class objects print like structs, with `weak` fields as `<weak>` and objects already being printed as `<cycle>` | 11.9, 14.7 |
| 53 | `chi doc` output | Markdown: `index.md` plus one page per module of the root package, listing exported declarations and their public members with their `///` comments. A `///` block at the start of a file, followed by a blank line, describes the module | 22.1 |
| 54 | The error type of `capture` | When every call in the action declares its errors and together they name exactly one type, `capture` returns `Outcome<T, ThatType>`; otherwise the failure holds any `Error`. Inferred error sets aren't known when `capture` is checked | 16.10 |
| 55 | Which errors `await` produces | `await` can produce the errors of every call spawned in the same function, whichever task it waits for. A task leaves the function or lambda that started it only as an argument (17.3), so any other task came in through a parameter: its errors aren't part of the function's own set or contract, and are added at each call that passes it one. The spawner's own error set includes them as well, wherever the `spawn` is, except for a task awaited on the spot (17.5) | 16.4, 16.9, 17.5 |
| 56 | C structs by value | Structs marked `@layout("C")` or `@packed`, with fields of C types or fixed-size arrays of them, cross C calls by value in both directions. The compiler lowers them as Clang does for each target: the Windows x64 convention, System V on x86-64 Linux and macOS (with register accounting), and AAPCS64 on ARM64 (homogeneous float aggregates in vector registers). A C function's Chimera name may differ from its symbol: `@extern("C", "Symbol")` | 19.1, 19.3, 19.6 |
| 57 | Linking C libraries | `[native]` in `chimera.toml` lists libraries and their directories, with `[native.windows]`, `[native.linux]` and `[native.macos]` adding per operating system. A program links the libraries of its whole package graph, in package order with later duplicates kept, so static linkers resolve every symbol | 19.3, 22.3 |
| 58 | The C runtime on Windows | Programs carry the static part of the C runtime and use the C library that comes with Windows 10 and later (`ucrtbase.dll`), unless a package of the program sets `c-runtime = "dynamic"` under `[native.windows]`, which most prebuilt MSVC libraries need. A link failure caused by a library built for the DLL runtime says to add it | 22.3 |
| 59 | `std.process.run` | The program is found on the `PATH`, gets the null device as its input, and its output and error output are collected separately. It's started while its task holds the scheduler (so no other task's pipes leak into it) and waited for without, so other tasks run meanwhile. An exit by signal reports 128 plus the signal number | 21.3 |
| 60 | `std.random` | xoshiro256** seeded with SplitMix64, written in Chimera; `between` uses rejection sampling, so it has no bias. The module functions share one generator, seeded from the operating system's random source on first use and kept in a protected module variable | 21.3 |
| 61 | Language server scope | `chi lsp` reports every error of a package, or every warning once it has no errors. While a file doesn't compile, hover, definition and completion use the last version that did for the unchanged start of the file, and member completion compiles a copy without the half-typed member | 22.5 |
| 62 | Reporting every error | The lexer skips the rest of a line with an error; the parser resumes at the next statement, member, or unindented declaration; the binder carries on with the next statement, function or declaration. A name whose declaration failed (a variable, function, type, global or import) is poisoned, so its uses aren't reported again. A file with lexical errors reports only those, syntax errors stop checking before name binding, and error-set inference, concurrency checks and warnings run once there are no other errors | 23.5 |
| 63 | Installing `chi` | `chi` is the compiler written in Chimera. `scripts/install.ps1` builds it with a released one (`scripts/fetch-chi.ps1`) and then with itself, and puts it into `~/.chimera/bin` with its runtime, the standard library (`std`) and LLVM 20's C library, and records clang in `toolchain.json` beside it. `chi` looks for clang in `CHIMERA_CLANG`, then `toolchain.json`, then beside itself, then the usual LLVM 20 locations and `PATH`; it loads LLVM's library from its own folder, by the same name on every system of a kind (`LLVM-C.dll`, `libLLVM-C.so`, `libLLVM-C.dylib`). A release (`install.ps1` or `install.sh` from GitHub) holds the same: LLVM's own library on Windows x64, and elsewhere the libLLVM package's, which needs nothing else from the system; on Windows it also brings clang, lld-link and llvm-ar, and links with MSVC's C runtime and the Windows SDK from Visual Studio, which `chi doctor` checks; on Linux and macOS any system clang links, and the system `ar` stands in for llvm-ar | 22.1 |
| 64 | `std.http` | Windows uses WinHTTP, which the runtime links only into programs that make requests; Linux and macOS load the system's libcurl on the first request, so building and linking need no curl development files. Requests follow redirects, decompress responses, time out after 30 seconds unless told otherwise, and run while other tasks do. Bodies are bytes; `body` is their text with invalid UTF-8 replaced | 21.3 |
| 65 | Text that isn't UTF-8 | Strings are always valid UTF-8. `fs.read` and `File.readLine` fail on other bytes and point to `fs.readBytes`. Text a program can't choose to read as bytes (arguments, environment variables, file names, process output, HTTP headers and bodies) has each invalid byte replaced with U+FFFD | 21.2, 21.3 |
| 66 | C callbacks | A function type made of C types is allowed as an `@extern` parameter. The compiler passes a generated C-ABI wrapper around the function; the argument must be a function or a lambda without captures, it can't throw, and C must call it on the calling task's thread during a call into C | 19.3 |
| 67 | Calendar dates | `DateTime` is a struct of calendar fields and an offset from UTC in minutes, using the proleptic Gregorian calendar for every year and no leap seconds. The local offset comes from the operating system's rules for the computer's time zone. Named time zones aren't supported yet, since they need a time zone database | 21.3 |
| 68 | `std.net` | `Connection` and `Listener` are structs sharing a `shared class` that owns the socket, so they can be sent to tasks, one task can write while another reads, and the socket closes when the last copy goes away. Sockets don't block: each wait polls in quarter-second slices, so `close()` from another task ends it on every system. Connections set TCP_NODELAY, and a listener on `::` also takes IPv4 connections. A TLS listener's connections share its credentials: OpenSSL's server context, which sends the certificates after the server's in the PEM text too, or on Windows Schannel's, for which the key is imported into the user's key store under a new name and deleted once Schannel has acquired the credentials (Schannel runs in another process and can't use a key held only in this one). Schannel sends the chain Windows builds from its stores and the certificate's authority information, not the rest of the PEM text | 21.3 |
| 69 | `std.regex` | Leftmost-first matching, with no backreferences or lookaround, and at most 100,000 instructions a pattern. The runtime finds matches with an automaton over UTF-8 bytes whose states are made as a text needs them, after skipping, with vectors, to bytes that a match can start with or must hold; groups, very large patterns and texts that need too many states use a Pike virtual machine. `\d`, `\w`, `\s` and `\b` are ASCII; `(?i)` uses one-character case mappings, so `ß` doesn't match `SS`. An empty match right after the previous match is skipped, as in Go | 21.4 |
| 70 | Braces in patterns | One-line raw strings, `"""\d{2,3}"""`, hold patterns as written; three or more quotes delimit them, as in C#, so `"""` itself can appear inside four | 3.6, 21.4 |
| 71 | `std.hash` and `std.encoding` | MD5, SHA-1, SHA-256, SHA-512, CRC-32, FNV-1a, hex and base64 are written in C in the runtime for speed, and HMAC in Chimera on top of them. Decoding bad hex or base64 gives `null` rather than an error type | 21.3 |
| 72 | `std.csv` | RFC 4180, plus: blank lines are skipped, a UTF-8 byte order mark is ignored, and a lone `\r` ends a line. `records` requires every row to have as many fields as the header; `format` quotes only fields that need it, and writes a row of one empty field as `""` so it reads back | 21.3 |
| 73 | `std.args` | Parsers are values built a rule at a time. `-h` and `--help` come back as `ArgsError.HelpRequested(help)` so that `parse` never prints, while `parseOrExit` prints the help and exits with 0, or prints the mistake with a hint and exits with 2. A negative number such as `-5` is a value, not an option | 21.3 |
| 74 | Debugging | Debug info describes values with the layouts the compiler gives them, so any DWARF or CodeView debugger works; strings, lists, maps and sets are references to runtime objects, made readable by an LLDB Python formatter and a natvis file rather than by a custom debug adapter. The VS Code `chimera` launch type delegates to the C/C++ extension on Windows, or CodeLLDB or LLDB DAP | 22.5 |
| 75 | `std.net` UDP and TLS | A `UdpSocket` with an empty host is an IPv6 socket that also takes IPv4, and it ignores the ICMP "port unreachable" that Windows would otherwise report on the next receive. TLS runs over the same non-blocking socket: Schannel on Windows (TLS 1.3 from Windows 10 1809, where `SCH_CREDENTIALS` exists), and OpenSSL 3 loaded with `dlopen` on Linux and macOS (`libssl.so.3`, or Homebrew's `openssl@3`), so programs don't link it. A server closing without TLS's `close_notify` ends the stream rather than failing, as HTTP/1.1 servers often do; a connection reset during the handshake is reported as `Tls`. There's no server side yet | 21.3 |
| 76 | `std.compress` | Deflate is written in C in the runtime: LZ77 with hash chains and lazy matching, blocks that end where the data changes, and Huffman coding that picks stored, fixed or dynamic ones; the output is usually a little smaller than zlib's at the same level. The inflater decodes with tables, and checks every code and the CRC-32 or Adler-32 trailer | 21.3 |
| 77 | `std.process.start` | The child gets pipes for its input and output (and error output when captured); the read ends are not inherited by later children. It gets no other file or socket that this program has open, so closing a connection here ends it even while the child runs. `wait()` closes its input first, so a program reading to the end finishes. On POSIX, `SIGPIPE` is ignored so writing to a child that ended gives an error instead of ending this program | 21.3 |
| 78 | Leak report | A debug build records each class instance it creates, with its type and source position, in a table whose index the instance keeps in the second hidden word debug builds give class objects, so forgetting a freed instance takes constant time. At exit, the runtime runs each leaked instance's destroy function as a dry run, in which releasing records a reference instead, the destructor and weak clearing are skipped, and lists, maps and boxes are looked inside; Tarjan's algorithm then finds the cycles among the references, and a breadth-first search the shortest loop to show for each | 18.5 |
| 79 | `std.sqlite` | SQLite 3.55's amalgamation is compiled into the runtime (`runtime/third_party/sqlite`), without extension loading, deprecated interfaces or shared cache and with FTS5 and math functions, so only programs that open a database contain it and it's the same on every target. Each operation holds its connection from preparing a statement to finishing it, so one task at a time uses the connection's SQLite objects; a task finding it held waits without the baton, and statements run without it, so SQLite's own locks are never waited for while holding the baton. Connections wait five seconds for another connection's lock. A query reads all its rows into a list | 21.3 |
| 80 | Object layout | A class object is a header (its reference count and destroy function), one hidden word that points at a record made when the object first needs a weak cell or a lock for sharing across tasks (debug builds add a second word, for the leak report), and its fields. `T?` of a reference type (a string, list, map, set, class, error or task) is a pointer, null for none, since references are never null; other optionals are a flag and the value. Small objects come from free lists kept per size, each block starting with 8 bytes that hold its size | 7.3, 14 |
| 81 | Tuple assignment | `(a, b) = value` evaluates `value`, keeps it in a hidden variable, then evaluates each place and assigns it from left to right, so an index in a later place sees what earlier places were assigned. A tuple literal on the right takes its elements' types from the places, as a plain assignment does | 6.10 |
| 82 | Exported variables | `@export("name")` on a top-level variable names its symbol; a `var` is read-only data and a `mut var` writable. On Windows the symbol is `dllexport`, so executables export it, as drivers expect of `NvOptimusEnablement`; elsewhere it's an ordinary global symbol | 19.4 |
| 83 | Overlapping `mut` arguments | Each `mut` argument is a variable and a path of fields and elements into it. Two overlap when they have the same variable and neither path leaves the other by a different field before reaching an element of a list or map: elements count as the same, since their indexes can be equal and passing one makes the list unique for the call. A mutating method's receiver counts as one of its call's `mut` places. Fields of class objects and places behind pointers aren't checked, as before | 10.2 |
| 84 | Literals in generic calls | Before a generic call's arguments are bound, its result type is matched with the expected type, giving the type arguments it fixes. A numeric literal argument whose parameter still needs an unknown type argument is bound as that type, if it's numeric; arguments bound earlier win over the expected type, so `largest(x, 1.0)` with an `f64` `x` stays `f64` | 15.2 |
| 85 | Tasks in generic code | A generic function is checked as it's written, where a value of type `T` isn't known to hold a task. Each copy of it is checked again, so an object, an interface value or a lambda that would hold a task only in the copy for `Task<int>` is CHI0018 at its place in the generic function, and sending a `T` to a task is CHI0017 there in the copy for a plain class. A class whose type argument is a task is reported where that type is written or inferred, if the caller can see it | 15.3, 17.3, 17.4 |
| 86 | Following what's sent | The check runs on the finished copies of generic functions, on the whole program, so an interface's member stands for what the types that are ever used as that interface have for it. A variable counts as holding everything it's ever given, in whatever order. The result of a function is followed with the arguments of that call; its parameters, once a value is sent from inside it, with those of every call. An `Error` value isn't followed | 14.6, 17.4 |
