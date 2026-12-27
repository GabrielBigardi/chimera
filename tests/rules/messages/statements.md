# Statements

Loops, assignments, `try` and the others (8, 16.6).

## This jump has no matching enclosing loop

```chimera in main
while (true)
{
    var f := () =>
    {
        break // error CHI0099: this jump has no matching enclosing loop
    }
}

for (i in [1])
{ }
break // error CHI0099: this jump has no matching enclosing loop

while (limit > 99)
{ }
continue // error CHI0099: this jump has no matching enclosing loop

break // error CHI0099: this jump has no matching enclosing loop

while (true)
{
    break nowhere // error CHI0099: this jump has no matching enclosing loop
}

continue // error CHI0099: this jump has no matching enclosing loop
```

## This variable needs an initializer

```chimera in main
var a: int // error CHI0099: this variable needs an initializer
```

```chimera each
var a: int // error CHI0099: this variable needs an initializer
```

## Tuple destructuring must name every element of a matching tuple

```chimera in main
var t: (int, string)? = null
var (a, b) := t // error CHI0099: tuple destructuring must name every element of a matching tuple

var (a, b) := (1, 2, 3) // error CHI0099: tuple destructuring must name every element of a matching tuple

var (a, b) := 3 // error CHI0099: tuple destructuring must name every element of a matching tuple
```

## This expression's value isn't used

```chimera in main
other.outside // error CHI0025: this expression's value isn't used

var a := 1
a + 2 // error CHI0025: this expression's value isn't used
```

## `??=` requires an optional variable

```chimera in main
mut var a := 1
a ??= 2 // error CHI0099: `??=` requires an optional variable
```

## `…` can't assign to a tuple of places

```chimera in main
mut var a := 1
(a, a) += (1, 2) // error CHI0099: `+=` can't assign to a tuple of places
```

## The places a tuple is assigned to have no labels

```chimera in main
mut var a := 1
(x: a, y: a) = (1, 2) // error CHI0099: the places a tuple is assigned to have no labels
```

## A tuple assignment needs a tuple with one element for each place

```chimera in main
mut var a := 1
(a, a) = 3 // error CHI0099: a tuple assignment needs a tuple with one element for each place

mut var a := 1
(a, a) = (1, 2, 3) // error CHI0099: a tuple assignment needs a tuple with one element for each place
```

## `…` is declared `never`, so it can't return

```chimera each
function never2(): never
{
    return // error CHI0099: `never2` is declared `never`, so it can't return
}
```

## This return doesn't match the function's return type

```chimera in main
return 3 // error CHI0099: this return doesn't match the function's return type
```

```chimera each
function nothing()
{
    return 3 // error CHI0099: this return doesn't match the function's return type
}

function something(): int
{
    return // error CHI0099: this return doesn't match the function's return type
}
```

## This value can't be iterated

```chimera in main
for (i in 3) // error CHI0099: this value can't be iterated
{ }

for (i in origin) // error CHI0099: this value can't be iterated
{ }
```

## The loop's names don't match the tuple elements

```chimera in main
for ((a, b) in [1]) // error CHI0099: the loop's names don't match the tuple elements
{ }

for ((a, b, c) in byKey) // error CHI0099: the loop's names don't match the tuple elements
{ }
```

## A loop can't take values from an iterator of optionals

```chimera each
function walk(gaps: Iterator<int?>)
{
    for (gap in gaps) // error CHI0099: a loop can't take values from an iterator of optionals
    {
        print(gap)
    }
}
```

## `…` isn't a top-level or static `mut var`

```chimera in main
lock (limit) // error CHI0099: `limit` isn't a top-level or static `mut var`
{ }

var a := 1
lock (a) // error CHI0099: `a` isn't a top-level or static `mut var`
{ }
```

## This catch clause can never run

```chimera in main
try
{ }
catch
{ }
catch (e: Fault) // error CHI0012: this catch clause can never run
{ }

try
{ }
catch (e: Fault)
{ }
catch (f: Fault) // error CHI0012: this catch clause can never run
{ }
```

## Deferred code can't `return`

```chimera in main
defer
{
    if (limit > 1)
    { }
    else
    {
        return // error CHI0041: deferred code can't `return`
    }
}

defer
{
    try
    { }
    catch
    {
        return // error CHI0041: deferred code can't `return`
    }
}

defer
{
    try
    { }
    finally
    {
        return // error CHI0041: deferred code can't `return`
    }
}

defer
{
    lock (total)
    {
        return // error CHI0041: deferred code can't `return`
    }
}

defer
{
    unsafe
    {
        return // error CHI0041: deferred code can't `return`
    }
}

defer
{
    defer return // error CHI0041: deferred code can't `return`
}

defer return // error CHI0041: deferred code can't `return`

defer
{
    if (limit > 1)
    {
        return // error CHI0041: deferred code can't `return`
    }
    else
    {
        switch (limit)
        {
            _ => return
        }
    }
}
```

## Deferred code can't `…` out of itself

```chimera in main
defer
{
    outer: while (true)
    {
        while (true)
        {
            break outer
        }
        break elsewhere // error CHI0041: deferred code can't `break` out of itself
    }
}

while (true)
{
    defer break // error CHI0041: deferred code can't `break` out of itself
}

defer
{
    try
    {
        continue // error CHI0041: deferred code can't `continue` out of itself
    }
    finally
    { }
}
```
