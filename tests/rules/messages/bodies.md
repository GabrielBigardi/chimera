# Functions

Lambdas, `return` and what functions are given (10).

## Test `…` is declared twice

```chimera
test "one"
{
    assert(origin.secret() == 1)
}

test "one" // error CHI0032: test `one` is declared twice
{ }

test "two"
{
    print(missing2) // error CHI0099: name `missing2` isn't declared
}
```

## `…` is declared `never`, but it can reach its end

```chimera each
function never1(): never // error CHI0023: `never1` is declared `never`, but it can reach its end
{ }
```

## `…` can end without returning a `…`

```chimera in main
function local(limit: int): int // error CHI0023: `local` can end without returning a `int`
{ }
```

```chimera each
function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        if (limit > 1)
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        if (limit > 1)
        { }
        else
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        try
        {
            break
        }
        catch
        { }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        try
        { }
        catch
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        try
        { }
        finally
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        while (true)
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        for (i in [1])
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        switch (limit)
        {
            1 => break
            _ => { }
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        lock (total)
        {
            break
        }
    }
}

function loop(): int // error CHI0023: `loop` can end without returning a `int`
{
    while (true)
    {
        unsafe
        {
            break
        }
    }
}

function end(): int // error CHI0023: `end` can end without returning a `int`
{
    if (limit > 1)
    {
        return 1
    }
    else
    { }
}

function end(): int // error CHI0023: `end` can end without returning a `int`
{
    try
    {
        return 1
    }
    catch
    { }
}

function end(): int // error CHI0023: `end` can end without returning a `int`
{
    for (i in [1])
    {
        return 1
    }
}

function end(): int // error CHI0023: `end` can end without returning a `int`
{
    switch (limit)
    {
        1 => return 1
        _ => { }
    }
}

function end(): int // error CHI0023: `end` can end without returning a `int`
{
    function inner(): int
    {
        return 1
    }
}

function noReturn(n: int): int // error CHI0023: `noReturn` can end without returning a `int`
{
    if (n > 1)
    {
        return 1
    }
}

function broken(): int // error CHI0023: `broken` can end without returning a `int`
{
    while (true)
    {
        break
    }
}
```

## A local or parameter named `…` is already in scope

```chimera in main
var a := 1
var a := 2 // error CHI0030: a local or parameter named `a` is already in scope

for (i, i in [1]) // error CHI0030: a local or parameter named `i` is already in scope
{ }

var a := 1
function local(a: int) // error CHI0030: a local or parameter named `a` is already in scope
{ }
```

## The constructor can finish without assigning …

```chimera each
class Other3
{
    mut a: int
    mut o: Other3?
    constructor(p: Other3) // error CHI0024: the constructor can finish without assigning `a`
    {
        p.a = 1
    }
}

class Late
{
    mut a: int
    b: string
    constructor(n: int) // error CHI0024: the constructor can finish without assigning `b`
    {
        a = n
    }
}

class Partly
{
    a: int
    b: int
    constructor(ok: bool) // error CHI0024: the constructor can finish without assigning `a`, `b`
    {
        if (ok) { a = 1 } else // error CHI0002: field `a` can't be changed because it isn't declared `mut`
        {
            throw Fault.Missing
        }
        a = 2 // error CHI0002: field `a` can't be changed because it isn't declared `mut`
    }
}
```

## Lambda parameter count doesn't match its expected type

```chimera in main
later(n => n, n => n) // error CHI0099: lambda parameter count doesn't match its expected type

print([1].reduce(0, (a) => a)) // error CHI0099: lambda parameter count doesn't match its expected type

apply(1, (a, b) => a) // error CHI0099: lambda parameter count doesn't match its expected type

var f: (int) => int = (a, b) => a // error CHI0099: lambda parameter count doesn't match its expected type

assertThrows(Fault.Missing, (n: int) => n) // error CHI0099: lambda parameter count doesn't match its expected type
```

## Lambda parameters are immutable

```chimera in main
var f := (mut n: int) => n // error CHI0099: lambda parameters are immutable
```

## This lambda parameter needs a type

```chimera in main
print(later(then: n => n + 1, make: () => 1)) // error CHI0099: this lambda parameter needs a type

var f := n => n // error CHI0099: this lambda parameter needs a type
```

## Initializer for `…` is part of a cycle

```chimera each
var a := b // error CHI0007: initializer for `a` is part of a cycle
var b := a

var ring := ring2 + 1 // error CHI0007: initializer for `ring` is part of a cycle
var ring2 := ring + 1

var ring := ring + 1 // error CHI0007: initializer for `ring` is part of a cycle
```

## A top-level `mut var` can't hold a plain class instance, because other tasks could use it at the same time

```chimera each
mut var a: Node? = null
// error CHI0035: a top-level `mut var` can't hold a plain class instance, because other tasks could use it at the same time

mut var a: Node[] = [] // error CHI0035: a top-level `mut var` can't hold a plain class…
```

## `…` isn't a C type, so C can't use the variable

```chimera each
@export("x")
var a := "text" // error CHI0099: `string` isn't a C type, so C can't use the variable
```
