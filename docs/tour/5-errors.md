# 5. Errors and cleanup

## Errors and traps

Chimera has two kinds of failure:

- An **error** is something that can go wrong in a correct program: a missing file, bad input, a
  network that's down. It's thrown, travels up through the callers until something catches it,
  and if nothing does, ends the program with exit code 1 and the error's message.
- A **trap** is a bug: an index out of range, overflow, division by zero, a failed `assert`,
  `panic(...)`. It stops the program at once, with a message and exit code 70. Traps can't be
  caught, so code never has to defend against impossible states.

## Throwing

Anything thrown implements the `Error` interface. Enums are the usual choice, one case per
failure; `message` has a generated default, and a type can write its own.

```chimera
enum ParseError impl Error
{
    Empty
    NotANumber(text: string)

    message: string => switch (this)
    {
        .Empty => "nothing to read"
        .NotANumber(text) => "'{text}' isn't a number"
    }
}

function parseAge(text: string): int
{
    if (text.isEmpty)
    {
        throw ParseError.Empty
    }
    var age := int.parse(text) ?? throw ParseError.NotANumber(text)
    return age
}

function main()
{
    print(parseAge("42"))
    try
    {
        parseAge("forty")
    }
    catch (error: ParseError)
    {
        print("couldn't read the age: {error.message}")
    }
}
```

```output
42
couldn't read the age: 'forty' isn't a number
```

Notice what isn't there: `parseAge` doesn't declare that it can fail, and calling it needs no
`try` in front. The compiler works out which errors every function can throw, from what it throws
and what it calls, and keeps track for you. `?? throw` turns a missing value into an error.

## Catching

`try` is always a block, followed by `catch` clauses and maybe a `finally`:

```chimera
import std.fs

function main()
{
    try
    {
        var text := fs.read("settings-that-dont-exist.txt")
        print(text)
    }
    catch (error: fs.IoError)
    {
        print("can't read the settings: {error.message}")
    }
    finally
    {
        print("done looking")
    }
}
```

```output
can't read the settings: settings-that-dont-exist.txt doesn't exist
done looking
```

- `catch (name: Type)` handles that error type; `catch (error: Error)`, or a bare `catch`,
  handles everything left, and goes last.
- Catching an error that nothing in the `try` can throw is a compile error, so stale `catch`
  clauses don't pile up.
- `finally` runs however the `try` ends: normally, through `return`, `break` or `continue`, or
  with an error that keeps traveling afterwards.

## Saying what can go wrong

A function can spell out its errors with `or`. The compiler then holds it to that contract, and
`throw` can use the leading dot:

```chimera
enum WithdrawError impl Error
{
    TooMuch(available: int)
    Negative
}

function withdraw(balance: int, amount: int): int or WithdrawError
{
    if (amount < 0)
    {
        throw .Negative
    }
    if (amount > balance)
    {
        throw .TooMuch(available: balance)
    }
    return balance - amount
}

function main()
{
    try
    {
        print(withdraw(100, 30))
        print(withdraw(100, 300))
    }
    catch (error: WithdrawError)
    {
        print(error)
    }
}
```

```output
70
TooMuch(available: 100)
```

Contracts suit exported functions, where they document the module for its users. Interfaces and
stored function values must declare their errors, since the compiler can't see the code behind
them: a variable or field that holds a function that can throw has a type such as
`() => int or WithdrawError`. Everywhere else, letting the compiler infer is fine; your editor
shows what a function can throw when you hover over it.

## Cleanup with `defer`

`defer` runs a statement when the block it's in ends, however it ends, so cleanup can sit right
next to the setup it undoes. Several defers run in reverse order:

```chimera
enum LoadError impl Error
{
    Missing(name: string)
}

function load(name: string, fail: bool): int
{
    print("open {name}")
    defer print("close {name}")
    defer
    {
        print("log that {name} was used")
    }
    if (fail)
    {
        throw LoadError.Missing(name)
    }
    return name.length
}

function main()
{
    print("size {load("config", false)}")
    try
    {
        load("assets", true)
    }
    catch (error: LoadError)
    {
        print("caught {error}")
    }
}
```

```output
open config
log that config was used
close config
size 6
open assets
log that assets was used
close assets
caught Missing(name: "assets")
```

- A `return` value is worked out first, then the deferred statements run.
- In a loop, a `defer` runs at the end of each round, including on `break` and `continue`.
- A deferred statement sees variables as they are when it runs.
- It can't `return`, or `break` or `continue` out of itself, and it can't throw: an error from
  cleanup would hide the one that may be ending the block, so catch it inside.

For things that must always be released, such as files and sockets, a class with a destructor
([next chapter](6-classes.md)) does it automatically; `defer` is for cleanup you want to write
out where it happens.

## Errors at the end of `main`

An error that escapes `main` ends the program: the message goes to standard error, and the exit
code is 1. The compiler notes which errors can escape `main` (as note CHI0400), so you can
decide which ones to handle.

## Keeping errors as values

`capture` runs a function and gives back an `Outcome`, `.Success(value)` or `.Failure(error)`,
for when you'd rather collect errors than stop at the first:

```chimera
function half(value: int): int
{
    if (value % 2 != 0)
    {
        throw OddError.Odd(value)
    }
    return value / 2
}

enum OddError impl Error
{
    Odd(value: int)
}

function main()
{
    for (value in [4, 7])
    {
        switch (capture(() => half(value)))
        {
            .Success(result) => print("half of {value} is {result}")
            .Failure(error) => print("failed: {error}")
        }
    }
}
```

```output
half of 4 is 2
failed: OddError.Odd(value: 7)
```

Next: [Classes and memory](6-classes.md).
