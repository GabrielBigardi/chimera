# Expressions

Operators, members and literals (7).

## This literal doesn't fit `f32`

```chimera in main
var a: f32 = 1e300 // error CHI0099: this literal doesn't fit `f32`
```

## This literal is too large for its floating-point type

```chimera each
var a: f32 = 340282356779733661637539395458142568448 // error CHI0099: this literal is too large for its floating-point type

var a: float = -0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF
// error CHI0099: this literal is too large for its floating-point type

var a: float = 100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000
// error CHI0099: this literal is too large for its floating-point type
```

## Integer literal doesn't fit `…`

```chimera in main
var a: u8 = 300 // error CHI0099: integer literal doesn't fit `u8`

var a: u8 = -1 // error CHI0099: integer literal doesn't fit `u8`

print(-9223372036854775809) // error CHI0099: integer literal doesn't fit `int`

print(9223372036854775808) // error CHI0099: integer literal doesn't fit `int`

print(99999999999999999999999999) // error CHI0099: integer literal doesn't fit `int`
```

```chimera each
var a: float = 18446744073709551616 / 0
var b := 18446744073709551616 // error CHI0099: integer literal doesn't fit `int`
```

## This array needs exactly … elements

```chimera in main
var a: int[2] = [1] // error CHI0099: this array needs exactly 2 elements
```

## An empty list needs a written type

```chimera in main
largest([]) // error CHI0099: an empty list needs a written type

var l := [] // error CHI0099: an empty list needs a written type
```

```chimera
struct Stack<T impl Describable>
{
    items: T[]
    index: Map<string, T>
    first: T? => items.first
    mut add(item: T): Stack<T>
    {
        items.push(item)
        index[item.describe()] = item
        return this
    }
    all(): string => items.map(item => item.describe()).join(",")
    static empty(): Stack<T> => Stack(items: [], index: [:]) // error CHI0099: an empty list needs a written type
    same(other: T): bool => items[0] == other // error CHI0099: this value or one of its fields doesn't support equality
}

function use()
{
    mut var s: Stack<Point> = Stack.empty() // error CHI0021: `Stack` can't convert automatically to `Stack<Point>`
    s.add(origin)
    print(s.first?.x ?? 0)
    var u := Stack.empty()
    var w := Stack(items: [origin], index: [:])
    var x := Stack(items: [1], index: [:]) // error CHI0099: `int` doesn't implement `Describable`
}
```

## An empty map needs a written type

```chimera in main
var m := [:] // error CHI0099: an empty map needs a written type
```

## Tuple element count doesn't match its type

```chimera in main
var t: (int, int) = (1, 2, 3) // error CHI0099: tuple element count doesn't match its type
```

## A tuple's labels must be distinct

```chimera in main
var t := (a: 1, a: 2) // error CHI0099: a tuple's labels must be distinct
```

## This element is labeled `…`, but `…` calls it `…`

```chimera in main
var t: (a: int, b: int) = (b: 1, a: 2) // error CHI0099: this element is labeled `b`, but `(a: int, b: int)` calls it `a`
```

## An object literal needs an expected struct type

```chimera in main
var p := { x: 1 } // error CHI0099: an object literal needs an expected struct type
```

## `…` has a custom constructor, so object literals can't build it

```chimera in main
var a: Account = { owner: "" } // error CHI0099: `Account` has a custom constructor, so object literals can't build it
```

## `with` copies a struct value

```chimera in main
print(Node(value: 1) with { value: 2 }) // error CHI0099: `with` copies a struct value

print(limit with { x: 1 }) // error CHI0099: `with` copies a struct value
```

## `…` has no field `…`

```chimera in main
print(origin with { z: 1 }) // error CHI0099: `Point` has no field `z`
```

## Field `…` is changed twice

```chimera in main
print(origin with { x: 1, x: 2 }) // error CHI0099: field `x` is changed twice
```

## `await` needs a task

```chimera in main
print(await 3) // error CHI0099: `await` needs a task
```

## A task can't await while holding a protected variable's lock

```chimera in main
lock (total)
{
    var f := () => await spawn work(1)
    print(await spawn work(1)) // error CHI0019: a task can't await while holding a protected variable's lock
}

lock (total)
{
    print(await spawn work(1)) // error CHI0019: a task can't await while holding a protected variable's lock
}
```

## Operator `…` doesn't accept `…`

```chimera in main
print(-true) // error CHI0099: operator `-` doesn't accept `bool`

var a := -"a" // error CHI0099: operator `-` doesn't accept `string`

print(~1.5) // error CHI0099: operator `~` doesn't accept `float`
```

```chimera each
var least := ~1.5 // error CHI0099: operator `~` doesn't accept `float`

var opposite := -"text" // error CHI0099: operator `-` doesn't accept `string`
```

## An unsigned value can't be negated

```chimera in main
var a: u8 = 3
print(-a) // error CHI0021: an unsigned value can't be negated
```

## `spawn` takes a call

```chimera in main
spawn limit // error CHI0099: `spawn` takes a call
```

## A spawned call can't take `mut` arguments

```chimera in main
mut var d := Dial()
spawn d.reset() // error CHI0017: a spawned call can't take `mut` arguments

mut var a := 1
mut var b := 2
spawn swap(mut a, mut b) // error CHI0017: a spawned call can't take `mut` arguments
```

## Only function calls can be spawned

```chimera in main
spawn print(1) // error CHI0099: only function calls can be spawned
```

## `??` needs an optional value on its left

```chimera in main
print(limit ?? 3) // error CHI0099: `??` needs an optional value on its left

var a := null ?? 3 // error CHI0099: `??` needs an optional value on its left
```

## Pointers convert to other pointers, `usize` or `isize`

```chimera in main
unsafe
{
    mut var n := 1
    var p := &n
    print(p as i32) // error CHI0099: pointers convert to other pointers, `usize` or `isize`
    print((3 as u8) as u8*) // error CHI0099: pointers convert to other pointers, `usize` or `isize`
}

unsafe
{
    mut var n := 1
    var p := &n
    print(p as i32) // error CHI0099: pointers convert to other pointers, `usize` or `isize`
}

unsafe
{
    print((3 as u8) as u8*) // error CHI0099: pointers convert to other pointers, `usize` or `isize`
}

unsafe
{
    print(1.5 as u8*) // error CHI0099: pointers convert to other pointers, `usize` or `isize`
}
```

## `as` converts numbers, and lists and fixed-size arrays of them

```chimera in main
print(true as int) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print([1] as int) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print([1.5] as int[2]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

var a: int[3] = [1, 2, 3]
print(a as float[2]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them
print(a as float[]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print(Level.High as string) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print("a" as int) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print(origin as int) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

print(["a"] as int[]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them
```

## Only lists, arrays and maps support indexing

```chimera in main
print(limit[0]) // error CHI0099: only lists, arrays and maps support indexing

print("abc"[0]) // error CHI0099: only lists, arrays and maps support indexing
```

## Generic function `…` needs its type arguments from a call

```chimera in main
unsafe
{
    callBack(largest, 3) // error CHI0099: generic function `largest` needs its type arguments from a call
}

var f := largest // error CHI0099: generic function `largest` needs its type arguments from a call
```

```chimera
@extern("C")
function apply2(action: (i32) => i32): i32

function same2<T>(value: T): T => value

function use()
{
    unsafe
    {
        print(apply2(same2)) // error CHI0099: generic function `same2` needs its type arguments from a call
    }
}
```

## `…` isn't a value

```chimera in main
print(other) // error CHI0099: `other` isn't a value

print(print == print) // error CHI0099: `print` isn't a value

print(Point) // error CHI0099: `main.Point` isn't a value

print(fs) // error CHI0099: `std.fs` isn't a value
```

```chimera
function shadow(limit: int, Point: int): int => limit + Point

function shadow2(add: (int) => int): int => add(3)

function shadow3()
{
    var limit := "a"
    print(limit.length)
    var print2 := print // error CHI0099: `print` isn't a value
}
```

## `…` has no static member `…`

```chimera in main
print(Point.missing) // error CHI0099: `Point` has no static member `missing`
```

## This enum case needs its associated values

```chimera in main
print(Shape.Circle) // error CHI0099: this enum case needs its associated values

var s: Shape = .Circle // error CHI0099: this enum case needs its associated values
```

## `…` is a method

```chimera in main
print(origin.total) // error CHI0099: `total` is a method

var f := origin.total // error CHI0099: `total` is a method

var act := Point.origin().total // error CHI0099: `total` is a method
print(act())
```

```chimera
@extern("C")
function apply2(action: (i32) => i32): i32

struct Adds
{
    by: i32
    add(value: i32): i32 => value + by
    use() { unsafe
    {
        print(apply2(add)) // error CHI0099: `add` is a method
    }
    }
}
```

```chimera each
struct Doer
{
    x: int
    double(): int => x * 2
    run(): () => int => double // error CHI0099: `double` is a method
}
```

## `…` has no property `…`

```chimera in main
print("a".rawValue) // error CHI0099: `string` has no property `rawValue`

print(3.length) // error CHI0099: `int` has no property `length`

print(byKey.first) // error CHI0099: `Map<string, int>` has no property `first`

print(limit.cString) // error CHI0099: `int` has no property `cString`

print(Shape.Empty.rawValue) // error CHI0099: `Shape` has no property `rawValue`

print(origin.missing) // error CHI0099: `Point` has no property `missing`

print(limit.missing) // error CHI0099: `int` has no property `missing`

print((1, 2).a) // error CHI0099: `(int, int)` has no property `a`

print(origin.x.y.z) // error CHI0099: `int` has no property `y`

print(Fault.Missing.message.length.message) // error CHI0099: `int` has no property `message`
```

```chimera
export function named(n: int, by: int = 2): int => n * by
var aName := 3

function use(): int => named(by: 3, n: aName) + main.limit + main.named(2) + main.missing
// error CHI0099: `() => void` has no property `limit`
```

## A thrown value must implement `Error`

```chimera in main
throw 3 // error CHI0099: a thrown value must implement `Error`

throw Point(x: 1) // error CHI0099: a thrown value must implement `Error`
```
