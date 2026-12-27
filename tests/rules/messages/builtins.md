# Built-in members

Those of strings, lists, maps and the others that every program has (21).

## `assertEqual` needs two values

```chimera in main
assertEqual(1) // error CHI0099: `assertEqual` needs two values
```

## `assertThrows` needs an expected error and an action

```chimera in main
assertThrows(1) // error CHI0099: `assertThrows` needs an expected error and an action
```

## The expected value must implement `Error`

```chimera in main
assertThrows(1, () => 1) // error CHI0099: the expected value must implement `Error`
```

## The action must be a zero-argument function

```chimera in main
assertThrows(Fault.Missing, 3) // error CHI0099: the action must be a zero-argument function

capture(3) // error CHI0099: the action must be a zero-argument function
```

## `…` takes one type

```chimera in main
sizeOf() // error CHI0099: `sizeOf` takes one type

print(sizeOf(a: int)) // error CHI0099: `sizeOf` takes one type
```

## `…` needs a concrete type

```chimera in main
sizeOf(Describable) // error CHI0099: `sizeOf` needs a concrete type
```

## This argument must be a type

```chimera in main
sizeOf(3) // error CHI0099: this argument must be a type
```

## `capture` takes one function

```chimera in main
capture() // error CHI0099: `capture` takes one function
```

## `capture` needs an action that produces a value

```chimera in main
print(capture(() => panic("x"))) // error CHI0099: `capture` needs an action that produces a value

capture(() => print(1)) // error CHI0099: `capture` needs an action that produces a value
```

## This function takes a copied value

```chimera in main
print(mut limit) // error CHI0099: this function takes a copied value
```

## Missing required argument `…`

```chimera in main
print(3.format()) // error CHI0099: missing required argument `radix`

add() // error CHI0099: missing required argument `a`

add(b: 1) // error CHI0099: missing required argument `a`

var f := (n: int) => n
f() // error CHI0099: missing required argument `argument1`
f(1, 2) // error CHI0099: this argument has no matching parameter
f("a") // error CHI0021: `string` can't convert automatically to `int`

Account() // error CHI0099: missing required argument `owner`

print() // error CHI0099: missing required argument `value`

panic() // error CHI0099: missing required argument `message`

function local(a: int)
{ }
local() // error CHI0099: missing required argument `a`
local(b: 1) // error CHI0099: this argument has no matching parameter
```

## `toString` takes no arguments

```chimera in main
print([1].toString(2)) // error CHI0099: `toString` takes no arguments
```

## `toJson` takes no arguments

```chimera in main
print([1].toJson(2)) // error CHI0099: `toJson` takes no arguments
```

## `…` has no method `…`

```chimera in main
print((0..<3).missing()) // error CHI0099: `range` has no method `missing`

print(origin.missing()) // error CHI0099: `Point` has no method `missing`

print(3.missing()) // error CHI0099: `int` has no method `missing`

var d: Describable = Point(x: 1)
d.move(1) // error CHI0099: `Describable` has no method `move`

other.shared1.move(1) // error CHI0099: `int` has no method `move`
```

```chimera
struct Fielded
{
    link: (int) => int
    plain: int
    both: int
}

extension Fielded
{
    link2(): int => link(1) // error CHI0099: `Fielded` has no method `link`
}

function use(f: Fielded): int => f.link(1) + f.link2() + f.plain(1) + f.link // error CHI0099: `Fielded` has no method `plain`
```

## Map has no method `…`

```chimera in main
print(byKey.missing()) // error CHI0099: map has no method `missing`
```

## Set has no method `…`

```chimera in main
mut var s: Set<int> = [1]
s.missing() // error CHI0099: set has no method `missing`
```

## String has no method `…`

```chimera in main
print("a".missing()) // error CHI0099: string has no method `missing`
```

## `flatten` needs a list of lists

```chimera in main
print([1].flatten()) // error CHI0099: `flatten` needs a list of lists
```

## `join` requires a list of strings

```chimera in main
print([1].join(",")) // error CHI0099: `join` requires a list of strings
```

## `sum` requires numeric elements

```chimera in main
print(["a"].sum()) // error CHI0099: `sum` requires numeric elements
```

## List has no method `…`

```chimera in main
print([1].missing()) // error CHI0099: list has no method `missing`

var values: int?[] = [1]
for (value in values.iterator()) // error CHI0099: list has no method `iterator`
{
    print(value)
}
```

## `reduce` needs an initial value and a combining function

```chimera in main
print([1].reduce(0)) // error CHI0099: `reduce` needs an initial value and a combining function
```
