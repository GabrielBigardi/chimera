# Errors

Which can come out of where (16).

## Deferred code can throw …

```chimera
function use()
{
    defer risky3() // error CHI0042: deferred code can throw `Fault`
}

function main()
{ }
```

```chimera
function use()
{
    defer // error CHI0042: deferred code can throw `Snag`
    {
        try
        {
            risky3()
        }
        catch (e: Fault)
        {
            throw Snag.Bad
        }
    }
}

function main()
{ }
```

```chimera
function use()
{
    defer print(1)
    defer unknown(3) // error CHI0042: deferred code can throw `Fault`
}

function main()
{ }
```

```chimera
function use()
{
    if (limit > 1)
    {
        defer risky3() // error CHI0042: deferred code can throw `Fault`
    }
}

function main()
{ }
```

```chimera
function use()
{
    var task := spawn risky(1)
    defer print(await task) // error CHI0042: deferred code can throw `Fault`
}

function main()
{ }
```

```chimera file second.chi
export function late()
{
    defer toss() // error CHI0042: deferred code can throw `Bad`
}

function toss()
{
    throw Bad.Thing
}

enum Bad impl Error
{
    Thing
}
```

```chimera whole
import second

function main()
{ }
```

## Function `…` can throw an error outside its contract

```chimera
function spawnedInside(): int
{
    mut var t := spawn work(1)
    try
    {
        t = spawn risky(1)
    }
    catch
    { }
    return await t
}

function awaitedInLambda(): int
{
    var t := spawn risky(1)
    try
    {
        print(await t)
    }
    catch
    { }
    var f := () => 1
    return f()
}

function limited(): int or Snag // error CHI0013: function `limited` can throw an error outside its contract
{
    mut var t := spawn work(1)
    try
    {
        t = spawn risky(1)
    }
    catch
    { }
    return 2
}

function main()
{ }
```

```chimera
function a(): void or Snag // error CHI0013: function `a` can throw an error outside its contract
{
    risky3()
}

function main()
{ }
```

```chimera
function a(n: int = unknown(1)): int or Snag => n // error CHI0013: function `a` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(): int or Snag => [1].map(n => risky(n))[0] // error CHI0013: function `a` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(f: () => int or Fault): int or Snag => f() // error CHI0013: function `a` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(): int or Snag => await spawn risky(1) // error CHI0013: function `a` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(): Point or Snag => Point.fromJson("") // error CHI0013: function `a` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(n: int): int => n > 1 ? b(n) : 1

function b(n: int): int => n > 2 ? a(n) : risky(n)

function d2(): int or Snag => a(1) // error CHI0013: function `d2` can throw an error outside its contract

function main()
{ }
```

```chimera
function a(): int or Snag // error CHI0013: function `a` can throw an error outside its contract
{
    function inner(): int => risky(1)
    return inner()
}

function main()
{ }
```

```chimera file second.chi
export function over(): int or Good => throw Bad.Thing // error CHI0013: function `over` can throw an error outside its contract

enum Bad impl Error
{
    Thing
}

enum Good impl Error
{
    Thing
}
```

```chimera whole
import second

function main()
{ }
```

## `…` is exported to C but can throw …

```chimera
@export("a")
function a() // error CHI0038: `a` is exported to C but can throw Fault
{
    risky3()
}

function main()
{ }
```

## A destructor can't throw

```chimera
class Closing
{
    value: int
    destructor() { risky3() } // error CHI0013: a destructor can't throw
}

function main()
{ }
```

## `…` can throw …, which `…` doesn't declare

```chimera
interface Runner
{
    run(): int
}

struct Fast impl Runner
{
    run(): int => risky(1) // error CHI0013: `run` can throw Fault, which `Runner` doesn't declare
}

function main()
{ }
```

```chimera
interface Runner
{
    run(): int or Snag
}

struct Fast impl Runner
{
    run(): int or Fault or Snag => risky(1) // error CHI0013: `run` can throw Fault, which `Runner` doesn't declare
}

function main()
{ }
```

```chimera
interface Runner
{
    run(): int
}

extension Point impl Runner
{
    run(): int => risky(1) // error CHI0013: `run` can throw Fault, which `Runner` doesn't declare
}

function main()
{ }
```

```chimera
interface Loader<T>
{
    load(): T or Fault
}

struct Slow impl Loader<int>
{
    load(): int or Snag => throw Snag.Bad // error CHI0013: `load` can throw Snag, which `Loader<int>` doesn't declare
}

function main()
{ }
```

```chimera
struct Bad impl Iterator<int>
{
    mut next(): int? => risky(1) // error CHI0013: `next` can throw Fault, which `Iterator<int>` doesn't declare
}

function main()
{ }
```

```chimera
struct Odd impl Comparable<Odd>
{
    a: int
    compareTo(other: Odd): int => risky(a - other.a)
    // error CHI0013: `compareTo` can throw Fault, which `Comparable<Odd>` doesn't declare
}

function main()
{ }
```

## Nothing in this `try` block can throw `…`

```chimera
function use()
{
    try
    {
        print(1)
    }
    catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print(risky(1))
    }
    catch (e: Snag) // error CHI0011: nothing in this `try` block can throw `Snag`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print(risky(1))
    }
    catch (e: Fault)
    {
        print(e.message)
    }
    catch (s: Snag) // error CHI0011: nothing in this `try` block can throw `Snag`
    {
        print(s.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        try
        {
            risky3()
        }
        catch (e: Fault)
        {
            print(e.message)
        }
    }
    catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        try
        {
            risky3()
        }
        catch
        {
            throw Snag.Bad
        }
    }
    catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    var task := spawn work(1)
    try
    {
        print(await task)
    }
    catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    var f := () =>
    {
        try
        {
            print(1)
        }
        catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
        {
            print(e.message)
        }
    }
    f()
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print(Point.fromJson(""))
    }
    catch (e: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera file second.chi
export function quiet()
{
    try
    {
        print(1)
    }
    catch (e: Bad) // error CHI0011: nothing in this `try` block can throw `Bad`
    {
        print(e.message)
    }
}

enum Bad impl Error
{
    Thing
}
```

```chimera whole
import second

function main()
{ }
```
