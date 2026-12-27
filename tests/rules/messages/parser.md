# Syntax

How a program is written (3 to 8).

## Expected `…`, found `…`

```chimera each
struct Point2
{
    x: int
    half => x / 2 // error CHI0099: expected `:`, found `=>`
}

interface Sized2 { size } // error CHI0099: expected `:`, found `}`
```

```chimera whole
function main() { print(1
// shared error CHI0099: expected `)`, found ``
```

```chimera whole
struct Point { half => 1 }
// error CHI0099: expected `:`, found `=>`
function main() { }
```

```chimera whole
interface Named { name => "a" }
// error CHI0099: expected `:`, found `=>`
function main() { }
```

## Expected a name

```chimera whole
function
// error CHI0099: expected a name
```

```chimera whole
struct
// error CHI0099: expected a name
```

```chimera whole
function main(,) { }
// error CHI0099: expected a name
```

## Expected the end of a statement

```chimera in main
var kind := Map<string, int> // error CHI0099: expected the end of a statement
```

```chimera each
var twice2: int?? = null // error CHI0099: expected the end of a statement
```

```chimera whole
var grid: int[-1] = []
// error CHI0099: expected the end of a statement
function main() { }
```

```chimera whole
var grid: int[x] = []
// error CHI0099: expected the end of a statement
function main() { }
```

## Imports must come before declarations

```chimera each
import { missing2 } from other // error CHI0099: imports must come before declarations

import nowhere // error CHI0099: imports must come before declarations
```

```chimera whole
function main() { }
import std.fs
// error CHI0099: imports must come before declarations
```

## Attributes can't be applied to imports

```chimera whole
@inline
// error CHI0099: attributes can't be applied to imports
import std.fs
function main() { }
```

## Attributes can't be applied to tests

```chimera whole
function main() { }
@inline
// error CHI0099: attributes can't be applied to tests
test "one" { }
```

## A test name must be constant text

```chimera whole
function main() { }
test "one {1}" { }
// error CHI0099: a test name must be constant text
```

## An attribute goes on its own line

```chimera whole
@inline function main() { }
// error CHI0099: an attribute goes on its own line
```

## A selective import can't have a module alias

```chimera whole
import { exists } from std.fs as files
// error CHI0099: a selective import can't have a module alias
function main() { }
```

## A function parameter needs a written type

```chimera whole
function twice(n) => n * 2
// error CHI0099: a function parameter needs a written type
function main() { }
```

## Only classes can be shared

```chimera whole
shared struct Point { x: int }
// error CHI0099: only classes can be shared
function main() { }
```

## … body isn't closed

```chimera whole
function main() { }
struct Point
{
    x: int
// shared error CHI0099: type body isn't closed
```

## Fields don't use `var`

```chimera whole
struct Point { var x: int }
// error CHI0099: fields don't use `var`
function main() { }
```

```chimera whole
interface Named { var name: string }
// error CHI0099: fields don't use `var`
function main() { }
```

## A … can't be static

```chimera whole
class Open { static constructor() { } }
// error CHI0099: a constructor can't be static
function main() { }
```

```chimera whole
class Open { static destructor() { } }
// error CHI0099: a destructor can't be static
function main() { }
```

## A destructor takes no parameters

```chimera whole
class Open { destructor(x: int) { } }
// error CHI0099: a destructor takes no parameters
function main() { }
```

## Only fields can be weak

```chimera whole
class Node { weak go() { } }
// error CHI0099: only fields can be weak
function main() { }
```

## This method needs a body

```chimera each
struct Gaps impl Iterator<int?>
{
    mut next(): int?? => null // error CHI0099: this method needs a body
}
function walk(mut gaps: Gaps) { for (gap in gaps) { print(gap) } }

struct Point2
{
    x: int
    @extern("C")
    abs3(value: i32): i32 // error CHI0099: this method needs a body
}
```

```chimera whole
struct Point { go() }
// error CHI0099: this method needs a body
function main() { }
```

## A computed property can't be weak or mutable

```chimera whole
struct Point { mut half: int => 1 }
// error CHI0099: a computed property can't be weak or mutable
function main() { }
```

## Type-level variables are declared with `static var`

```chimera whole
struct Point { static x: int }
// error CHI0099: type-level variables are declared with `static var`
function main() { }
```

```chimera whole
struct Point { static made: int = 0 }
// error CHI0099: type-level variables are declared with `static var`
function main() { }
```

## This declaration can't add stored fields

```chimera whole
extension int { extra: int }
// error CHI0099: this declaration can't add stored fields
function main() { }
```

```chimera whole
enum Color { Red
extra: int = 1 }
// error CHI0099: this declaration can't add stored fields
function main() { }
```

## Struct fields don't use `mut`

```chimera whole
struct Point { mut x: int }
// error CHI0099: struct fields don't use `mut`
function main() { }
```

## Only class fields can be weak

```chimera whole
struct Point { weak x: int }
// error CHI0099: only class fields can be weak
function main() { }
```

## Enum body isn't closed

```chimera whole
function main() { }
enum Color
{
    Red
// shared error CHI0099: enum body isn't closed
```

## Interfaces can't declare variables

```chimera whole
interface Named { static var name: string = "" }
// error CHI0099: interfaces can't declare variables
function main() { }
```

## A fixed-size array needs a non-negative length

```chimera whole
var grid: int[99999999999] = []
// error CHI0099: a fixed-size array needs a non-negative length
function main() { }
```

## Function type parameters have no labels

```chimera whole
var act: (n: int) => int = n => n
// error CHI0099: function type parameters have no labels
function main() { }
```

## A tuple type needs at least two elements

```chimera each
var many: (int?)? = null // error CHI0099: a tuple type needs at least two elements
```

```chimera whole
var one: (int) = 1
// error CHI0099: a tuple type needs at least two elements
function main() { }
```

```chimera whole
var one: (x: int) = 1
// error CHI0099: a tuple type needs at least two elements
function main() { }
```

## Block isn't closed

```chimera whole
function main()
{
    print(1)
// shared error CHI0099: block isn't closed
```

## Tuple destructuring needs at least two names

```chimera whole
function main() { var (a) := (1, 2) }
// error CHI0099: tuple destructuring needs at least two names
```

```chimera whole
function main() { for ((a) in [(1, 2)]) { } }
// error CHI0099: tuple destructuring needs at least two names
```

## `defer` runs its statement when the block ends, so a declaration there would be gone at once

```chimera whole
function main() { defer var x := 1 }
// error CHI0099: `defer` runs its statement when the block ends, so a declaration there would be gone at once
```

## Comparisons and ranges can't be chained

```chimera in main
var maker := limit<int> // error CHI0099: comparisons and ranges can't be chained

var made := Point<int> // error CHI0099: comparisons and ranges can't be chained

var made := (Point<int>) // error CHI0099: comparisons and ranges can't be chained

print([Point<int>]) // error CHI0099: comparisons and ranges can't be chained

other.outside<int> // error CHI0099: comparisons and ranges can't be chained
```

```chimera whole
function main() { print(1 < 2 < 3) }
// error CHI0099: comparisons and ranges can't be chained
```

```chimera whole
function main() { print(1 == 2 == 3) }
// error CHI0099: comparisons and ranges can't be chained
```

```chimera whole
function main() { print(1..<2..<3) }
// error CHI0099: comparisons and ranges can't be chained
```

## Expected an expression, found `…`

```chimera whole
function main() { print() }
function other() { print(1 +) }
// error CHI0099: expected an expression, found `)`
```

```chimera whole
function main() { var x := ) }
// error CHI0099: expected an expression, found `)`
```

```chimera whole
enum Shape { Box(a: int, b: int) }
function main()
{
    switch (Shape.Box(1, 2))
    {
        .Box(.., a) => { }
        // error CHI0099: expected an expression, found `..`
        // error CHI0099: `..` matches the remaining fields, so it comes last
    }
}
```

## Expected the end of the interpolation expression

```chimera whole
function main() { print("{1 2}") }
// error CHI0099: expected the end of the interpolation expression
```

## A tuple pattern needs at least two elements

```chimera whole
function main()
{
    switch ((1, 2))
    {
        (a) => { }
        // error CHI0099: a tuple pattern needs at least two elements
        _ => { }
    }
}
```

## Invalid floating-point literal

```chimera whole
function main() { print(1e999999) }
// error CHI0099: invalid floating-point literal
```

```chimera whole
function main() { print(1.5e) }
// error CHI0099: invalid floating-point literal
```

## Expected a literal pattern

```chimera whole
function main()
{
    switch (1)
    {
        [1] => { }
        // error CHI0099: expected a literal pattern
        // error CHI0099: expected the end of a statement
        _ => { }
    }
}
```
