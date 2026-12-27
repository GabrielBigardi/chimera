# Syntax

What a source file can have in it (3, 8). A file has every mistake reported at once, each one once.

## Numbers and texts

Literals must be whole, and fit their type (3.6).

```chimera shared
function main()
{
    ...
}
```

```chimera each
print(9223372036854775808) // error CHI0099: integer literal doesn't fit `int`

print(-9223372036854775809) // error CHI0099: integer literal doesn't fit `int`

print(0b2) // error CHI0099: invalid integer literal

print(0x_FF) // error CHI0099: integer literal is invalid or doesn't fit its type

print(12__34) // error CHI0099: integer literal is invalid or doesn't fit its type

print(42_) // error CHI0099: integer literal is invalid or doesn't fit its type

print("\u{D800}") // error CHI0099: invalid Unicode scalar value

print("\u{110000}") // error CHI0099: invalid Unicode scalar value

print("\u{}") // error CHI0099: invalid Unicode scalar value

print("\q") // error CHI0099: unknown string escape

print("{x}") // error CHI0099: name `x` isn't declared

var x := 😀 // error CHI0099: unexpected character `😀`
```

## Words of other languages

The help has Chimera's.

```chimera each
fn main() // error CHI0005: Chimera uses `function`
// help: replace this keyword with `function`
{
}

let x = 1 // error CHI0004: Chimera doesn't use `let`
// help: use `var x := 1` for a value that doesn't change, or `mut var x := 1` for one that does
```

## Assignment is a statement

It isn't a condition (7.6).

```chimera shared
function main()
{
    ...
}
```

```chimera each
mut var x := 1
if (x = 2) { } // error CHI0029: assignment is a statement and can't be used as an expression
```

## Every path returns

A function with a return type can't end without a value (8.6).

```chimera
function f(): int // error CHI0023: `f` can end without returning a `int`
{
    if (true)
    {
        return 1
    }
}

function main()
{ }
```

```chimera
function main(): int // error CHI0023: `main` can end without returning a `int`
{ }
```

One statement with a mistake doesn't also make its function seem to lack its return.

```chimera shared
...

function main()
{ }
```

```chimera
function find(item: Missing): int => 1 // error CHI0099: name `Missing` isn't declared

function use(): int
{
    return find(3)
}
```

```chimera
var broken := missing // error CHI0099: name `missing` isn't declared

function use(given: int?): int
{
    if (given == null)
    {
        return broken
    }
    return given
}
```

## Object literals

Right after `=>`, a brace starts a block, so an object literal needs parentheses (10.7).

```chimera shared
struct T
{
    title: string
}

...

function main()
{ }
```

```chimera each
function make(t: string): T => { title: t } // error CHI0028: an object literal right after `=>` needs parentheses

function make(t: string): T => { // error CHI0028: an object literal right after `=>` needs parentheses
    title: t,
}

function make(title: string): T => { // error CHI0028: an object literal right after `=>` needs parentheses
    title
}
```

```chimera shared
struct T
{
    title: string
}

function main()
{
    ...
}
```

```chimera each
var make := (t: string): T => { title: t } // error CHI0028: an object literal right after `=>` needs parentheses

var make := (t: string): T => { // error CHI0028: an object literal right after `=>` needs parentheses
    title: t,
}
```

## Several mistakes

Each is reported once, and nothing that only follows from another one.

```chimera
function main()
{
    var a := 1 + "x" // error CHI0020: a string can't be added to a non-string
    print(a.length)
    var b: string = 2 // error CHI0021: `int` can't convert automatically to `string`
    print(b)
    var c := missing // error CHI0099: name `missing` isn't declared
    print(c * 2)
}

function other(): int
{
    var text := "a" * 3 // error CHI0099: operator `*` needs numeric operands
    return text
}
```

```chimera
function main()
{
    var a := (1
    var b := 2 // error CHI0099: expected `)`, found `var`
    print(b)) // error CHI0099: expected the end of a statement
}
let c = 3 // error CHI0004: Chimera doesn't use `let`
struct S
{
    x: : int // error CHI0099: expected a name
    y: int
}
```

A place is first tried as part of a longer one, and then as a value; its error is reported once, as it is.

```chimera
class Node
{
    mut x: int
}

function main()
{
    var nodes := [Node(x: 1)]
    nodes[[1].map((n): int =>
    {
        return missing // error CHI0099: name `missing` isn't declared
    })[0]].x = 3
}
```
