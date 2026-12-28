# Types

What converts to what, what a type needs, and what generic types and functions can be given.

## Conversions

Only those that lose nothing happen by themselves (6.5).

```chimera shared
function main()
{
    ...
}
```

```chimera each
var x := 1
var y: float = x // error CHI0021: `int` can't convert automatically to `float`
```

Labeled tuples keep their labels (6.10), and `as` converts lists and arrays of numbers too (7.13).

```chimera shared
function main()
{
    ...
}
```

```chimera each
var range: (low: int, high: int) = (high: 1, low: 2)
// error CHI0099: this element is labeled `high`, but `(low: int, high: int)` calls it `low`

var point := (x: 1, x: 2) // error CHI0099: a tuple's labels must be distinct

var single := (x: 1) // error CHI0099: a tuple has at least two elements

mut var a := 1
mut var b := 2
(first: a, second: b) = (b, a) // error CHI0099: the places a tuple is assigned to have no labels

var names := ["a"]
print(names as int[]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

var pair: f32[2] = [1.0, 2.0]
print(pair as f32[3]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them

var values := [1.5]
print(values as f32[1]) // error CHI0099: `as` converts numbers, and lists and fixed-size arrays of them
```

## Raw values

One that is counted from the case before it must fit its type (12.5).

```chimera
enum Coded: u8
{
    A = 255
    B // error CHI0099: the raw value of `B`, 256, doesn't fit `u8`
}

function main()
{
    print(Coded.B)
}
```

```chimera
enum Coded: i8
{
    A = 127
    B // error CHI0099: the raw value of `B`, 128, doesn't fit `i8`
}

function main()
{
    print(Coded.B)
}
```

```chimera
enum Coded: u64
{
    A = 18446744073709551615
    B // error CHI0099: the raw value of `B`, 18446744073709551616, doesn't fit `u64`
}

function main()
{
    print(Coded.B)
}
```

```chimera
enum Coded: u8
{
    A = 254
    B
}

function main()
{
    print(Coded.B)
}
```

## Equality and comparison

`===` compares objects, not values (7.3).

```chimera
struct P
{
    x: int
}

function main()
{
    var a := P(x: 1)
    print(a === a) // error CHI0016: `===` asks whether two references are the same object, so it needs class instances
}
```

Whether a type parameter supports `==` depends on its constraints, not on what else the program uses. The keys of a
map and the elements of a set need it.

```chimera shared
interface Walk
{
    walk()
}

...

function main()
{ }
```

```chimera each
function same<T impl Walk>(a: T, b: T): bool => a == b // error CHI0099: this value or one of its fields doesn't support equality

struct Index<T impl Walk>
{
    places: Map<T, int> // error CHI0099: `T` can't be a map key or set element
}
```

```chimera
struct Index<T impl Walk>
{
    places: Set<T> // error CHI0099: `T` can't be a map key or set element
}

function least<T impl Comparable<T>>(a: T): T => a
```

```chimera
function largest<T impl Comparable<T>>(items: T[]): T? => items.first

struct P
{
    x: int
}

function main()
{
    print(largest([P(x: 1)])) // error CHI0099: `P` doesn't implement `Comparable<P>`
}
```

```chimera shared
function main()
{
    ...
}
```

```chimera each
var m: Map<float, int> = [:] // error CHI0099: `float` can't be a map key or set element
```

## Fields

They are checked once every type is declared, against types that come after them and their own type's constraints.

```chimera shared
...

function main()
{ }
```

```chimera
struct Index
{
    places: Map<Point, int> // error CHI0099: `Point` can't be a map key or set element
}

struct Point
{
    x: f64
}
```

```chimera
struct Trip
{
    path: Path<int>? // error CHI0099: `int` doesn't implement `Walk`
}

struct Path<T impl Walk>
{
    steps: T[]
}

interface Walk
{
    walk()
}
```

```chimera each
struct Index<T>
{
    places: Map<T, int> // error CHI0099: `T` can't be a map key or set element
}
```

```chimera
struct Trip
{
    path: Path<Step>
}

struct Path<T impl Walk>
{
    steps: T[]
}

struct Step impl Walk
{
    size: Missing // error CHI0099: name `Missing` isn't declared
    walk() { }
}

interface Walk
{
    walk()
}
```

What a type with an error lacks isn't an error too, even where it was already in use.

```chimera
interface Walk
{
    walk()
}

struct Holder
{
    node: Node
}

struct Node impl Walk
{
    size: Missing // error CHI0099: name `Missing` isn't declared
    value: int
    total(): int => value
    walk() { }
}

function show(holder: Holder)
{
    print(holder.node.value + holder.node.total())
    var walker: Walk = holder.node
    var other := holder.node with { value: 3 }
}

function main()
{ }
```

```chimera
interface Walk
{
    walk()
}

struct Holder
{
    node: Node
}

class Node
{
    value: int
    mut next: Tree<int>
    total(): int => value + next.item
    walk() { }
}

struct Tree<T> // error CHI0099: generic instantiation doesn't terminate
{
    item: T
    more: Tree<T?[]>[]
}

function show(holder: Holder)
{
    print(holder.node.next.item)
}

function main()
{ }
```

## What a type needs

A struct is stored whole, so it can't be in itself, and a type has every member of the interfaces it implements.

```chimera
struct Node // error CHI0036: struct `Node` contains itself
{
    next: Node?
}

function main()
{ }
```

```chimera
interface Named
{
    name(): string
}

struct P impl Named // error CHI0037: `P` is missing members of `Named`
{
    x: int
}

function main()
{ }
```

An interface's own name in its members means the interface, not the type that implements it, or a call through the
interface could give the method something else.

```chimera shared
interface Copyable
{
    copy(): Copyable
    merged(other: Copyable): int
}

...
```

```chimera
struct Stamp impl Copyable
{
    ink: int
    copy(): Stamp => this // error CHI0037: `copy` doesn't match `Copyable`
    merged(other: Copyable): int => 1
}
```

```chimera
struct Stamp impl Copyable
{
    ink: int
    copy(): Copyable => this
    merged(other: Stamp): int => other.ink // error CHI0037: `merged` doesn't match `Copyable`
}
```

```chimera each
function twice<T impl Copyable>(item: T): T => item.copy() // error CHI0021: `Copyable` can't convert automatically to `T`

function twice<T impl Copyable>(item: T): Copyable => item.copy().copy()
```

A constructor assigns every field that has no default.

```chimera
struct T
{
    a: int
    constructor(x: int) // error CHI0024: the constructor can finish without assigning `a`
    {
        if (x > 0)
        {
            this.a = x
        }
    }
}

function main()
{ }
```

## Generic types and functions

The type arguments must fit.

```chimera
function id<T>(value: T): T => value

function main()
{
    print(id<int, int>(1)) // error CHI0033: `id` takes 1 type argument, not 2
}
```

A type that needs itself with ever larger arguments would never end.

```chimera shared
...

function main()
{ }
```

```chimera each
class Node<T> // error CHI0099: generic instantiation doesn't terminate
{
    mut next: Node<Node<T>>? = null
}

struct Pair<A, B> // error CHI0099: generic instantiation doesn't terminate
{
    other: Pair<(A, A), B>*
}

enum Tree<T> // error CHI0099: generic instantiation doesn't terminate
{
    Leaf
    Branch(both: Tree<Tree<T>>[])
}
```

So would functions that call themselves, or each other, with ever larger types.

```chimera
function grow<T>(value: T, times: int): int => times == 0 ? 0 : grow([value], times - 1) + 1
// error CHI0099: generic instantiation doesn't terminate

function main()
{
    print(grow(1, 3))
}
```

```chimera
function left<T>(value: T, n: int): int => n == 0 ? 1 : right((value, 1), n - 1)

function right<T>(value: T, n: int): int => n == 0 ? 1 : left([value], n - 1)
// error CHI0099: generic instantiation doesn't terminate

function main()
{
    print(left(1, 3))
}
```

```chimera
struct Box<T>
{
    value: T
    wrap(n: int): int => n == 0 ? 1 : Box(value: [value]).wrap(n - 1) // error CHI0099: generic instantiation doesn't terminate
}

function main()
{
    print(Box(value: 1).wrap(3))
}
```

## Leading dots and attributes

`.A` needs a type that is expected there (7.10), and each attribute is for certain declarations (19.1).

```chimera
enum E
{
    A
}

function main()
{
    var x := .A // error CHI0027: a leading-dot member needs an expected type
}
```

```chimera
@frobnicate // error CHI0099: `@frobnicate` isn't a struct attribute
struct P
{
    x: int
}

function main()
{ }
```

## A generic type tells a generic function its type

Inside the type, `this` and other values of it have its own type parameters.

```chimera whole
class Box<T>
{
    mut items: T[] = []

    size(): int => sizeOf(this)

    both(other: Box<T>): int => sizeOf(other) + sizeOf<T>(this)

    firstOr(other: T): T => first(this, other)

    wrongly(): string => first(this, "none") // error CHI0021: `string` can't convert automatically to `T`
}

struct Pair<A, B>
{
    left: A
    right: B

    turned(): Pair<B, A> => turn(this)

    twice(): Pair<A, B> => turn(turn(this))
}

function sizeOf<T>(box: Box<T>): int => box.items.length

function first<T>(box: Box<T>, other: T): T => box.items.first ?? other

function turn<A, B>(pair: Pair<A, B>): Pair<B, A> => Pair(left: pair.right, right: pair.left)
```
