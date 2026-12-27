# Other mistakes

Every code in the specification has an example in one of these pages. Here are those that no other page is about, with
the help that `chi` gives.

## Declarations

```chimera shared
function main()
{
    ...
}
```

```chimera each
var x = 1 // error CHI0001: a `var` needs either a type or `:=`
// help: write `var x := 1` to let the compiler infer the type, or `var x: int = 1`
print(x)
```

```chimera
print("hello") // error CHI0006: code can't run outside a function
// help: move this line into `main`; nothing runs before `main` starts
function main() { }
```

```chimera
function twice(n: int): int => n * 2

function twice(text: string): string => text + text // error CHI0032: the name `twice` is declared more than once
// help: rename it; Chimera doesn't overload functions

function main()
{ }
```

## `switch`

It covers every case, and each arm can match (9.3).

```chimera shared
enum Color
{
    Red
    Green
    Blue
}

function name(color: Color): string => switch (color)
{
    ...
}

function main()
{
    print(name(.Red))
}
```

```chimera each
.Red => "red"
.Green => "green"
// shared error CHI0009: this `switch` doesn't handle every `Color`
// help: add an arm for `.Blue`, or `_` for everything else

.Red => "red"
.Green => "green"
.Red => "crimson" // error CHI0010: this switch arm can never match
// help: remove the duplicate arm
.Blue => "blue"
```

## Conditions and statements

A condition is a `bool` (7.6), and a value that a statement gives is there to be used (7.15).

```chimera shared
function main()
{
    ...
}
```

```chimera each
var items := [1, 2]
if (items.length) // error CHI0015: a condition must be a `bool`
// help: use an explicit comparison, such as `!items.isEmpty`
{
    print("some")
}

var n := 1
n + 1 // error CHI0025: this expression's value isn't used
// help: assign it to a variable, or remove it
```

## `try` and `defer`

```chimera shared
enum Problem impl Error
{
    Bad
}

function risky(): int => throw Problem.Bad

function main()
{
    ...
}
```

```chimera each
try { print(risky()) } // error CHI0034: a `try` needs a `catch` or `finally`
// help: add a handler or a `finally` block

try
{
    print(risky())
}
catch
{
    print("any")
}
catch (error: Problem) // error CHI0012: this catch clause can never run
// help: remove it, or move it before the catch-all clause
{
    print(error)
}

defer
{
    return // error CHI0041: deferred code can't `return`
    // help: deferred code always runs to its end; move the decision before `defer`
}

defer risky() // error CHI0042: deferred code can throw `Problem`
// help: catch it inside the deferred code, with `try` and `catch`; an error there would replace the one that may be ending the block
```

## Words of other languages

```chimera
struct Point
{
    x: int
}
function main() { print(new Point(x: 1)) } // error CHI0039: Chimera doesn't use `new`
// help: use a constructor call or an object literal
```

```chimera
function risky() throws { } // error CHI0040: errors are inferred and `try` is only a block
// help: use `or ErrorType` for a contract and a `try` block to handle errors
function main() { risky() }
```

## Imports

```chimera
import std.fs // warning CHI0301: import `std.fs` isn't used
// help: remove the unused import

function main()
{ }
```
