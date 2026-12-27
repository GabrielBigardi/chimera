# Signatures

A function's parameters and types, and what a type implements (10, 13).

## A property needs a type

```chimera each
struct Halves
{
    x: int
    half: void => print(x) // error CHI0099: a property needs a type
}
```

## Class methods are never `mut`

```chimera each
class Counter2
{
    mut n: int = 0
    mut raise() { n += 1 } // error CHI0099: class methods are never `mut`
}
```

## Parameter `…` is declared twice

```chimera in main
function local(a: int, a: int) // error CHI0030: parameter `a` is declared twice
{ }
```

## A mutable parameter needs a caller's variable and can't have a default

```chimera each
function set(mut n: int = 1) // error CHI0099: a mutable parameter needs a caller's variable and can't have a default
{ }
```

## An external function has no body

```chimera each
@extern("C")
function abs2(value: i32): i32 => value // error CHI0099: an external function has no body
```

## `@extern` functions never throw

```chimera
@extern("C")
function risky9(): i32 or Fault2 // error CHI0099: `@extern` functions never throw

enum Fault2 impl Error
{
    Bad
}
```

```chimera
enum Fault2 impl Error
{
    Bad
}

@extern("C")
function risky9(): i32 or Fault2 // error CHI0099: `@extern` functions never throw
```

## Function `…` needs a body

```chimera each
function nothing(): int // error CHI0099: function `nothing` needs a body
```

## Only top-level functions can be exported to C

```chimera each
struct Point2
{
    x: int
    @export("made") // error CHI0099: only top-level functions can be exported to C
    made(): i32 => 1
}
```

## `@…` takes no arguments

```chimera each
@inline("yes") // error CHI0099: `@inline` takes no arguments
function small(): int => 1
```

## `@blocking` marks a C function

```chimera each
@blocking // error CHI0099: `@blocking` marks a C function
function wait2()
{ }
```

## `@…` can't be applied to a function

```chimera each
@packed // error CHI0099: `@packed` can't be applied to a function
function small()
{ }

@packed // error CHI0099: `@packed` can't be applied to a function
function small(): int => 1
```

## `@extern` needs the C calling convention

```chimera each
@extern("Pascal") // error CHI0099: `@extern` needs the C calling convention
function old(): i32
```

## Only top-level functions can be external

```chimera each
struct Point2
{
    @extern("C") // error CHI0099: only top-level functions can be external
    abs3(value: i32): i32 => 1
}
```

## `…` isn't a valid C symbol name

```chimera each
@extern("C", "two words") // error CHI0099: `two words` isn't a valid C symbol name
function old(): i32
```

## `…` isn't a C type

```chimera each
@extern("C")
function any<T>(value: T): i32 // error CHI0099: `T` isn't a C type

@extern("C")
function text(value: string) // error CHI0099: `string` isn't a C type

@extern("C")
function text(): string // error CHI0099: `string` isn't a C type

@export("many")
function many2<T>(value: T): i32 => 1 // error CHI0099: `T` isn't a C type
```

## C functions take values

```chimera each
@extern("C")
function change2(mut value: i32) // error CHI0099: C functions take values
```

## A C function can't be generic

```chimera each
@export("many")
function many2<T>(): i32 => 1 // error CHI0099: a C function can't be generic

@extern("C")
function any<T>(): i32 // error CHI0099: a C function can't be generic
```

## Field `…` doesn't have the type that `…` requires

```chimera
interface Tall
{
    height: int
}

struct Tower impl Tall // error CHI0037: field `height` doesn't have the type that `Tall` requires
{
    height: string
}
```

## Default member `…` of a generic interface must be implemented

```chimera
interface Twice2<T>
{
    once(): T
    twice(): T => once()
}

struct Two impl Twice2<int> // error CHI0037: default member `twice` of a generic interface must be implemented
{
    once(): int => 1
}

struct Three impl Twice2<int>, Twice2<string> // error CHI0037: default member `twice` of a generic interface must be implemented
{
    once(): int => 1
}
```

```chimera
interface Fresh<T>
{
    make(): T => panic("none")
}

class Maker impl Fresh<int> // error CHI0037: default member `make` of a generic interface must be implemented
{ }

function use(maker: Fresh<int>): int => maker.make()
```

## `…` is missing members of `…`

```chimera
interface Tall
{
    height(): int
}

struct Tower impl Tall // error CHI0037: `Tower` is missing members of `Tall`
{
    height: int
}
```

## `…` must be a … to implement `…`

```chimera
interface Tall
{
    height: int
}

struct Tower impl Tall
{
    height(): int => 1 // error CHI0037: `height` must be a property to implement `Tall`
}
```

## `…` doesn't match `…`

```chimera
struct Gaps impl Iterator<int?>
{
    mut next(): int? => null // error CHI0037: `next` doesn't match `Iterator<int?>`
}

function use()
{
    for (i in Gaps())
    { }
}
```

```chimera
interface Stays
{
    go()
}

struct Car impl Stays
{
    x: int
    mut go() { x = 1 } // error CHI0037: `go` doesn't match `Stays`
}
```

```chimera
struct Gaps impl Iterator<int?>
{
    mut next(): int? => null // error CHI0037: `next` doesn't match `Iterator<int?>`
}

function walk(mut gaps: Gaps)
{
    for (gap in gaps) // error CHI0099: a loop can't take values from an iterator of optionals
    {
        print(gap)
    }
}
```
