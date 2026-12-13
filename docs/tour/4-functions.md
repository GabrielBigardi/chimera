# 4. Functions, interfaces and generics

## Lambdas

A lambda is a function written where it's used, with `=>`. Parameter types usually come from
where it goes; a lambda with several statements uses a block.

```chimera
function main()
{
    var numbers := [4, 8, 15, 16, 23, 42]
    var evens := numbers.filter(n => n % 2 == 0)
    var total := numbers.reduce(0, (sum, n) => sum + n)
    var labels := numbers.map(n =>
    {
        var size := n > 15 ? "big" : "small"
        return "{n} is {size}"
    })
    print(evens)
    print(total)
    print(labels[0])
}
```

```output
[4, 8, 16, 42]
108
4 is small
```

## Functions as values

A function type is written `(ParameterTypes) => ReturnType`. A named function can be used as a
value too:

```chimera
function twice(value: int): int => value * 2

function applyAll(values: int[], step: (int) => int): int[] => values.map(step)

function main()
{
    var square: (int) => int = x => x * x
    print(applyAll([1, 2, 3], square))
    print(applyAll([1, 2, 3], twice))
}
```

```output
[1, 4, 9]
[2, 4, 6]
```

A lambda captures the variables it uses *by value*, when it's created: later changes don't reach
it, and it can't change them. That's what makes every lambda safe to hand to another task.

```chimera
function main()
{
    mut var greeting := "hello"
    var greet := () => print(greeting)
    greeting = "goodbye"
    greet()
}
```

```output
hello
```

Functions can also be declared inside other functions, with the same capture rule. A struct
field can hold a function, and is called like a method: `renderer.link(target)`. A parameter you
don't need can be named `_`, as many times as needed: `(_, _) => 0`.

## Interfaces

An interface lists what a type must provide. A type says which interfaces it implements with
`impl`; there's no inheritance between types.

```chimera
interface Shape
{
    area(): float
    name: string

    // A method with a body is a default that types may replace.
    describe(): string => "{name} with area {area().format(decimals: 1)}"
}

struct Square impl Shape
{
    side: float

    name: string => "square"

    area(): float => side * side
}

struct Circle impl Shape
{
    radius: float

    name: string => "circle"

    area(): float => 3.14159 * radius * radius

    describe(): string => "a round {name}"
}

function main()
{
    var shapes: Shape[] = [Square(side: 2.0), Circle(radius: 1.0)]
    for (shape in shapes)
    {
        print(shape.describe())
    }
}
```

```output
square with area 4.0
a round circle
```

`Shape[]` holds any value whose type implements `Shape`. Built-in interfaces include `Error`
(anything that can be thrown), `Comparable<T>` (has an order) and `Iterator<T>` (can be looped
over with `for`).

## Generics

Functions, structs and enums can take type parameters, in `< >`. `impl` constrains what a type
parameter must support, and type arguments are inferred where they're used:

```chimera
function largest<T impl Comparable<T>>(items: T[]): T?
{
    mut var best: T? = null
    for (item in items)
    {
        if (best == null || item > best)
        {
            best = item
        }
    }
    return best
}

struct Pair<A, B>
{
    first: A
    second: B

    swapped(): Pair<B, A> => Pair(first: second, second: first)
}

function main()
{
    print(largest([3, 9, 4]) ?? 0)
    print(largest(["pear", "apple", "plum"]) ?? "")
    var pair := Pair(first: "Ada", second: 1815)
    print(pair.swapped())
}
```

```output
9
plum
Pair(first: 1815, second: "Ada")
```

Each use with different types gets its own compiled copy, so generic code runs as fast as code
written for one type. When a call can't infer a type, write it: `sync.Channel<int>()`.

## Iterators

A type that implements `Iterator<T>`, with a `mut next(): T?` that gives `null` at the end, works
in a `for` loop:

```chimera
struct Countdown impl Iterator<int>
{
    current: int

    mut next(): int?
    {
        if (current == 0)
        {
            return null
        }
        current -= 1
        return current + 1
    }
}

function main()
{
    for (n in Countdown(current: 3))
    {
        print(n)
    }
}
```

```output
3
2
1
```

## Extensions

An extension adds methods, properties or an interface to a type that already exists, including
built-in ones. It applies in its module, and in modules that import it when it's `export`ed.

```chimera
extension string
{
    isBlank: bool => trim().isEmpty

    shout(): string => toUpper() + "!"
}

extension int
{
    isEven: bool => this % 2 == 0
}

function main()
{
    print("   ".isBlank)
    print("hey".shout())
    print(4.isEven)
}
```

```output
true
HEY!
true
```

Next: [Errors and cleanup](5-errors.md).
