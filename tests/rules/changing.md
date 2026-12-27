# What can change

A `var` holds the same value for as long as it exists. What changes is declared with `mut` (5.3).

## Variables

One declared with `var`, or a parameter without `mut`, can be neither assigned nor changed in place.

```chimera shared
function main()
{
    ...
}
```

```chimera each
var x := 1
x = 2 // error CHI0002: `x` can't be changed because it was declared with `var`

var xs := [1]
xs.push(2) // error CHI0003: `xs` can't be changed because it was declared with `var`

mut var x := 1
var f := () =>
{
    x = 2 // error CHI0002: `x` is a captured copy and can't be changed
}
```

```chimera
function f(x: int)
{
    x = 2 // error CHI0002: `x` can't be changed because parameters are immutable
}

function main()
{ }
```

## Fields and methods

A method that changes its value is declared with `mut`, and so is an object's field that changes (11.4, 14.2).

```chimera
struct C
{
    v: int = 0
    mut bump()
    {
        v += 1
    }
}

function main()
{
    var c := C()
    c.bump() // error CHI0003: `c` can't be changed because it was declared with `var`
}
```

```chimera
struct C
{
    v: int = 0
    bump()
    {
        v += 1 // error CHI0002: `this` can't be changed because the method isn't `mut`
    }
}

function main()
{ }
```

```chimera
class C
{
    v: int = 0
}

function main()
{
    var c := C()
    c.v = 2 // error CHI0002: field `v` can't be changed because it isn't declared `mut`
}
```

## The help

It shows the declaration to write, with `mut` where it goes: after `export` or `static`.

```chimera
export var limit := 3

function main()
{
    limit = 4 // error CHI0002: `limit` can't be changed because it was declared with `var`
    // help: declare it as `export mut var limit := 3` if it needs to change
}
```

```chimera
struct Point
{
    x: int
    static var made: int = 3
}

function main()
{
    Point.made = 4 // error CHI0002: `made` can't be changed because it was declared with `var`
    // help: declare it as `static mut var made: int = 3` if it needs to change
}
```

```chimera
function main()
{
    var items := [1]
    items = [] // error CHI0002: `items` can't be changed because it was declared with `var`
    // help: declare it as `mut var items := [1]` if it needs to change
}
```

## Assigning to a tuple of places

`(a, b) = value` assigns to places that exist and can change (6.10).

```chimera shared
function main()
{
    ...
    print("{a} {b}")
}
```

```chimera each
var a := 1
mut var b := 2
(a, b) = (b, a) // error CHI0002: `a` can't be changed because it was declared with `var`

mut var a := 1
mut var b := 2
(a, b) += (1, 2) // error CHI0099: `+=` can't assign to a tuple of places

mut var a := 1
mut var b := 2
(a, b) = (1, 2, 3) // error CHI0099: a tuple assignment needs a tuple with one element for each place

mut var a := 1
mut var b := 2
(a, b) = 3 // error CHI0099: a tuple assignment needs a tuple with one element for each place

mut var a := 1
mut var b := ""
(a, b) = ("", 2) // error CHI0021: `string` can't convert automatically to `int`
```
