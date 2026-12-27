# Errors

Which errors a function can throw is inferred, or written after `or`. Where a call can go anywhere, they have to be
written (16.4, 16.5).

```chimera shared
enum Failure impl Error
{
    Bad
}

function fail(): int => throw Failure.Bad

...
```

## Functions as values

A function type says which errors can come out, so one that can throw others doesn't fit it (16.9).

```chimera shared
function main()
{
    ...
}
```

```chimera each
var f := fail // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare

var callbacks := [fail] // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare

mut var f: () => int = () => 1
f = fail // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare

var f := true ? fail : () => 1 // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare

var f: Map<string, () => int> = ["a": fail] // error CHI0026: this function can throw `Failure`, which the type it's…

mut var f: (() => int)[] = []
f.push(fail) // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare

var f := fail // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare
try
{
    print(f())
}
catch (error: Failure)
{ }
```

```chimera
function pick(bad: bool): () => int => bad ? fail : () => 1
// error CHI0026: this function can throw `Failure`, which the type it's…

function main()
{ }
```

```chimera
function main()
{
    function inner(): int => fail()
    var f := inner // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare
}
```

```chimera
function run(action: () => int = fail): int => action() // error CHI0026: this function can throw `Failure`, which the type it's…

function main()
{ }
```

Nor can it be given to a function that keeps it, or gives it back.

```chimera
mut var kept: (() => int)[] = []

function keep(action: () => int)
{
    kept.push(action)
}

function main()
{
    keep(fail)
    // error CHI0026: this function can throw `Failure`, but `keep` keeps the one it's given, and the type of `action` doesn't declare that
}
```

```chimera
function same(action: () => int): () => int => action

function also(action: () => int): () => int => same(action)

function main()
{
    also(fail)()
    // error CHI0026: this function can throw `Failure`, but `also` keeps the one it's given, and the type of `action` doesn't declare that
}
```

```chimera
function later(action: () => int): () => int => () => action()

function main()
{
    later(fail)()
    // error CHI0026: this function can throw `Failure`, but `later` keeps the one it's given, and the type of `action` doesn't declare that
}
```

```chimera
function hold<T>(item: T): T[] => [item]

function main()
{
    var f := hold(fail) // error CHI0026: this function can throw `Failure`, which the type it's stored as doesn't declare
}
```

```chimera
interface Runner
{
    run(action: () => int): int
}

function use(runner: Runner): int => runner.run(fail)
// error CHI0026: this function can throw `Failure`, which the type it's passed as doesn't declare

function main()
{ }
```

## Catching

A `catch` for an error that can't happen is a mistake (16.6).

```chimera
function main()
{
    try
    {
        print(1)
    }
    catch (error: Failure) // error CHI0011: nothing in this `try` block can throw `Failure`
    { }
}
```

## Contracts

An interface lists what its methods can throw, a destructor can throw nothing, and neither can a function that C
calls.

```chimera whole
enum Bad impl Error
{
    Oops
}

interface Saver
{
    save(): void
}

struct S impl Saver
{
    save() // error CHI0013: `save` can throw Bad, which `Saver` doesn't declare
    {
        throw Bad.Oops
    }
}

function main()
{ }
```

```chimera whole
enum Bad impl Error
{
    Oops
}

class C
{
    destructor() // error CHI0013: a destructor can't throw
    {
        throw Bad.Oops
    }
}

function main()
{ }
```

```chimera whole
enum Bad impl Error
{
    Oops
}

@export("risky")
function risky(): i32 // error CHI0038: `risky` is exported to C but can throw Bad
{
    throw Bad.Oops
}

function main()
{ }
```

## `capture`

Its result names the error type if the function declares a single one, and `Error` otherwise (16.10).

```chimera whole
enum E impl Error
{
    Bad
}

function f(): int or E => throw .Bad

function g(): int => f()

function main()
{
    var a: Outcome<int, E> = capture(() => f())
    var b: Outcome<int, E> = capture(() => g())
    // error CHI0021: `Outcome<int, Error>` can't convert automatically to `Outcome<int, E>`
    print("{a} {b}")
}
```
