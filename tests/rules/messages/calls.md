# Calls

Arguments, constructors and methods (7.11, 10.3).

## A leading-dot member needs an expected type

```chimera in main
var n: int = .parse("1") ?? 0 // error CHI0027: a leading-dot member needs an expected type

var p: Point = .missing() // error CHI0027: a leading-dot member needs an expected type
var q: Point = .missing // error CHI0027: a leading-dot member needs an expected type

print(.Circle) // error CHI0027: a leading-dot member needs an expected type

print(.Circle(1)) // error CHI0027: a leading-dot member needs an expected type
```

```chimera each
function two(n: int): int or Fault or Snag
{
    if (n > 1)
    {
        throw .Missing // error CHI0027: a leading-dot member needs an expected type
    }
    if (n > 2)
    {
        throw Snag.Bad
    }
    throw Fault.Missing
}
```

## `?.` requires an optional receiver

```chimera in main
print(origin?.x) // error CHI0099: `?.` requires an optional receiver
print(origin?.total()) // error CHI0099: `?.` requires an optional receiver

Point(x: 1)?.move(1) // error CHI0099: `?.` requires an optional receiver
```

## Positional arguments must come before named arguments

```chimera in main
add(a: 1, 2) // error CHI0099: positional arguments must come before named arguments
```

## This argument has no matching parameter

```chimera in main
print(unknown2(1), 2) // error CHI0099: this argument has no matching parameter

var f := Stamp().press
print(f(1, 2)) // error CHI0099: this argument has no matching parameter
print(Stamp().press("a")) // error CHI0021: `string` can't convert automatically to `int`
print(Stamp().ink(1)) // error CHI0099: `Stamp` has no method `ink`

print(Level.adder(1, 2)) // error CHI0099: this argument has no matching parameter

print((0..<3).toList(1)) // error CHI0099: this argument has no matching parameter

add(1, 2, 3, 4) // error CHI0099: this argument has no matching parameter

add(d: 1, a: 2) // error CHI0099: this argument has no matching parameter

Point(1, 2, null, 4) // error CHI0099: this argument has no matching parameter

var p: Point = { z: 1 } // error CHI0099: this argument has no matching parameter

print(Shape.Empty(1)) // error CHI0099: this argument has no matching parameter

print(1, 2) // error CHI0099: this argument has no matching parameter
```

```chimera each
enum Coded: int
{
    A = limit
    B = add(1) // error CHI0099: this argument has no matching parameter
}
```

## Parameter `…` is supplied more than once

```chimera in main
var s := Shape.Square(name: "a", side: 1)
var u := Shape.Square(1, side: 2) // error CHI0099: parameter `side` is supplied more than once

add(1, a: 2) // error CHI0099: parameter `a` is supplied more than once

Point(x: 1, x: 2) // error CHI0099: parameter `x` is supplied more than once
```

## Parameter `…` needs `mut` at the call

```chimera in main
changeAll(names, "a") // error CHI0022: parameter `items` needs `mut` at the call

mut var l: float[] = []
changeAll(mut l, 1)
changeAll(l, 1) // error CHI0022: parameter `items` needs `mut` at the call

swap(1, 2) // error CHI0022: parameter `a` needs `mut` at the call

mut var a := 1
swap(a, a) // error CHI0022: parameter `a` needs `mut` at the call
```

## This parameter doesn't take a mutable argument

```chimera in main
add(mut limit) // error CHI0099: this parameter doesn't take a mutable argument
```

## A mutable argument must have exactly the parameter's type

```chimera in main
mut var a: u8 = 1
mut var b := 2
swap(mut a, mut b) // error CHI0021: a mutable argument must have exactly the parameter's type
```

## This `mut` argument is part of the value `…` changes

```chimera in main
mut var p := Point(x: 1)
p.grow(mut p.x) // error CHI0022: this `mut` argument is part of the value `grow` changes
```

## This `mut` argument overlaps an earlier one in the call

```chimera in main
mut var n := [1, 2]
spawn swap(mut n[0], mut n[1]) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var l := [1, 2]
swap(mut l[0], mut l[1]) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var l := [Point(x: 1)]
swap(mut l[0].x, mut l[0].y) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var m := [1: 1]
swap(mut m[1], mut m[2]) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var l := [Point(x: 1), Point(x: 2)]
swap(mut l[0].x, mut l[1].x) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var a := 1
swap(mut a, mut a) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var p := Point(x: 1)
swap(mut p.x, mut p.x) // error CHI0022: this `mut` argument overlaps an earlier one in the call

mut var a := 1
spawn swap(mut a, mut a) // error CHI0022: this `mut` argument overlaps an earlier one in the call
```

## This value isn't callable

```chimera in main
limit(3) // error CHI0099: this value isn't callable

origin() // error CHI0099: this value isn't callable
```

## A stored function value needs every argument

```chimera in main
print(Level.adder()) // error CHI0099: a stored function value needs every argument
```

## The type argument `…` of `…` can't be inferred

```chimera in main
Box() // error CHI0099: the type argument `T` of `Box` can't be inferred

Box(spare: null) // error CHI0099: the type argument `T` of `Box` can't be inferred

Tree.Leaf() // error CHI0099: the type argument `T` of `Tree` can't be inferred

largest() // error CHI0099: the type argument `T` of `largest` can't be inferred

apply(1, 2) // error CHI0099: the type argument `R` of `apply` can't be inferred
```

```chimera
function opt<T>(a: T?): T? => a

function both<T>(a: T, b: T): T => a

function use()
{
    print(opt(3))
    print(opt(null)) // error CHI0099: the type argument `T` of `opt` can't be inferred
    var x: string? = opt(null)
    print(both(1, 2.5)) // error CHI0021: `float` can't convert automatically to `int`
    print(both(1.5, 1))
    print(both([1], []))
    print(both([], [1])) // error CHI0099: an empty list needs a written type
    var y: f32 = both(1, 2)
    var z: float[] = both([1], [2]) // error CHI0021: `int[]` can't convert automatically to `float[]`
}
```

## A C callback must be a function, written by name or as a lambda

```chimera in main
unsafe
{
    var f: (i32) => i32 = n => n
    callBack(f, 3) // error CHI0099: a C callback must be a function, written by name or as a lambda
}
```

## A C callback can't capture values, and this one uses `…`

```chimera in main
unsafe
{
    var k: i32 = 3
    callBack(n => n + k, 3) // error CHI0099: a C callback can't capture values, and this one uses `k`
}
```

## `…` is a property

```chimera in main
print(origin.half()) // error CHI0099: `half` is a property
```

## `…` changes its value, so it can't be called through the interface `…`

```chimera in main
var r: Resettable = Dial()
r.reset() // error CHI0099: `reset` changes its value, so it can't be called through the interface `Resettable`
```

```chimera
function each<T impl Iterator<int>>(items: T)
{
    for (i in items)
    {
        print(i)
    }
}

function each2(items: Iterator<int>)
{
    for (i in items) // error CHI0099: `next` changes its value, so it can't be called through the interface `Iterator<int>`
    {
        print(i)
    }
}

function each3<T impl Iterator<T>>(items: T)
{
    for (i in items)
    {
        print(i)
    }
}

function each4<T>(items: T)
{
    for (i in items) // error CHI0099: this value can't be iterated
    {
        print(i)
    }
}
```

## This static member isn't callable

```chimera in main
print(Point.made()) // error CHI0099: this static member isn't callable

print(Point.zero()) // error CHI0099: this static member isn't callable
```

## Parse is provided on int and float

```chimera in main
print(u8.parse("1")) // error CHI0099: parse is provided on int and float
```

## `…` has no static function `…`

```chimera in main
print(Shape.fromRaw(1)) // error CHI0099: `Shape` has no static function `fromRaw`

print(Node.fromJson("")) // error CHI0099: `Node` has no static function `fromJson`

print(Shape.Missing(1)) // error CHI0099: `Shape` has no static function `Missing`

print(Point.missing()) // error CHI0099: `Point` has no static function `missing`

print(int.missing("1")) // error CHI0099: `int` has no static function `missing`

print(Point.total()) // error CHI0099: `Point` has no static function `total`
```

## Only generic functions and generic types take type arguments

```chimera in main
function inner(n: int): int => n
inner<int>(1) // error CHI0033: only generic functions and generic types take type arguments

Point.zero<int>() // error CHI0033: only generic functions and generic types take type arguments

add<int>(1) // error CHI0033: only generic functions and generic types take type arguments

limit<int>(3) // error CHI0033: only generic functions and generic types take type arguments
```

## `…` takes … type argument…, not …

```chimera in main
Cell<int, int>(value: 1) // error CHI0033: `main.Cell` takes 1 type argument, not 2

fillWith<int, int>(1, 2) // error CHI0033: `fillWith` takes 1 type argument, not 2

Box<int, int>(value: 1) // error CHI0033: `main.Box` takes 1 type argument, not 2

Point<int>(x: 1) // error CHI0033: `main.Point` takes 0 type arguments, not 1
```

## This enum case needs all of its associated values

```chimera in main
Tree.Fork(left: Tree.Leaf(value: 1)) // error CHI0099: this enum case needs all of its associated values
```

## Constructors take copied values

```chimera in main
var a := 1
Point(mut a) // error CHI0099: constructors take copied values
```

## This value is missing required field `…`

```chimera in main
Point() // error CHI0024: this value is missing required field `x`

print(Shape.Square(1)) // error CHI0024: this value is missing required field `name`
```
