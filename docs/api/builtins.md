# Built-in types and functions

These need no import. The [standard library's modules](index.md) build on them.

## Functions

| Function | What it does |
|---|---|
| `print(value)` | writes `value` as text, and a line break, to standard output |
| `printError(value)` | the same, to standard error |
| `panic(message)` | stops the program at once with a message (a trap) |
| `assert(condition)`, `assertEqual(actual, expected)`, `assertThrows(error, action)` | check a condition, mostly in tests: a failed check traps |
| `capture(action)` | runs `action` and gives back an `Outcome`: its value, or the error it threw |
| `sizeOf(Type)`, `alignOf(Type)` | a type's size and alignment in bytes, for C interop |

```chimera
function half(value: int): int
{
    assert(value % 2 == 0)
    return value / 2
}

function main()
{
    print(half(10))
    printError("this line goes to standard error")
}
```

```output
5
```

## Strings

A `string` is UTF-8 text that can't change; methods that edit it give back a new string.
Positions and lengths count characters, not bytes.

| Member | Gives |
|---|---|
| `length`, `byteLength`, `isEmpty` | the number of characters, the number of UTF-8 bytes, and whether it's `""` |
| `contains(text)`, `startsWith(text)`, `endsWith(text)` | `bool` |
| `indexOf(text)` | the position of the first match, or `null` |
| `slice(from, to)` | the characters from `from` up to `to` (or the end, when `to` is left out); also `text[from..<to]` |
| `split(separator)` | `string[]` |
| `replace(old, new)` | every `old` replaced |
| `trim()`, `trimStart()`, `trimEnd()` | without spaces, tabs and line breaks at the ends |
| `toLower()`, `toUpper()` | in lower or upper case |
| `repeat(count)`, `padStart(width, fill)`, `padEnd(width, fill)` | repeated, or filled to `width` characters (`fill` is a space if left out) |
| `chars()`, `bytes()` | `char[]`, or the UTF-8 bytes as `u8[]` |
| `string.fromUtf8(bytes)` | the text in UTF-8 bytes, or `null` when they aren't valid UTF-8 |
| `string.fromUtf8Lossy(bytes)` | the same, with each invalid byte replaced by U+FFFD |

Strings join with `+`, and `"{expression}"` puts any value inside a string. A raw string,
`"""like this"""`, has no escapes or interpolation; written over several lines, it loses the
indentation of its closing `"""`.

```chimera
function main()
{
    var name := "  Ada Lovelace "
    var clean := name.trim()
    print(clean.toUpper())
    print("{clean.length} characters, first name {clean.split(" ")[0]}")
    print(clean.replace("Ada", "Augusta").padStart(20, "."))
    print("""C:\no\escapes\{here}""")
}
```

```output
ADA LOVELACE
12 characters, first name Ada
....Augusta Lovelace
C:\no\escapes\{here}
```

## Characters

A `char` is one Unicode character, written `'a'`. `code` is its number, and
`char.fromCode(code)` gives the character for a number, or `null` if there's none.

| Member | Gives |
|---|---|
| `isDigit` | whether it's `0` to `9` |
| `isAsciiLetter`, `isAsciiAlphanumeric` | whether it's an ASCII letter, or a letter or digit |
| `isWhitespace` | whether it's a space, tab, line break or other Unicode space |
| `isUpper`, `isLower` | whether it's an upper- or lower-case letter, in any script |
| `toUpper()`, `toLower()` | the other case, or the character itself when it has none of its own (`'ß'.toUpper()` is `'ß'`) |

```chimera
function main()
{
    var word := "Ünïcode42"
    print(word.chars().count(character => character.isDigit))
    var swapped := word.chars()
        .map(character => "{character.isUpper ? character.toLower() : character.toUpper()}")
    print(swapped.join(""))
}
```

```output
2
üNÏCODE42
```

## Numbers

`int` is a 64-bit integer, `float` a 64-bit floating-point number, and `i8` to `i64`, `u8`
to `u64`, `isize`, `usize` and `f32` are the other sizes. Arithmetic that overflows stops the
program (a trap) instead of wrapping; `&+`, `&-` and `&*` wrap on purpose. Converting with `as`
checks the value fits, as in `count as u8`.

| Member | Gives |
|---|---|
| `int.parse(text)`, `float.parse(text)` | the number in `text`, or `null` |
| `abs()`, `min(other)`, `max(other)` | the absolute value, the smaller, the larger |
| `format(decimals)` on floats | text with that many decimals |
| `format(radix)` on integers | text in base 2 to 36 |

```chimera
function main()
{
    var total := (int.parse("40") ?? 0) + 2
    print(total)
    print(255.format(radix: 16))
    print((2.0 / 3.0).format(decimals: 3))
    print((-7).abs().max(5))
}
```

```output
42
ff
0.667
7
```

## Optionals

`T?` is a `T` or `null`. `value?.member` reads a member only when there's a value, `a ?? b`
gives `b` when `a` is `null`, and after `if (value != null)` the compiler knows `value` has
one.

## Lists

`T[]` is an ordered, growable list, such as `[1, 2, 3]`. Lists are values: assigning or
passing one gives a copy (made only when one of them changes).

| Member | Gives |
|---|---|
| `length`, `isEmpty`, `first`, `last`, `get(index)` | the size, and elements as `T?` |
| `list[index]` | an element; an index out of range is a trap |
| `slice(from, to)`, `list[from..<to]` | a new list of some of the elements |
| `contains(value)`, `indexOf(value)`, `find(test)`, `findIndex(test)` | whether, where, and which element matches |
| `any(test)`, `all(test)`, `count(test)` | tests over the elements |
| `filter(test)`, `map(transform)`, `reduce(initial, combine)` | new lists, or one value |
| `sortBy(key, descending)`, `sorted()`, `reversed()` | new lists in another order (`sortBy` keeps equal elements in order) |
| `join(separator)`, `sum()`, `min()`, `max()` | for lists of strings or numbers |
| `flatten()` | for a list of lists, one list of all their elements |
| `a + b` | a new list with the elements of both |

Changing a list needs a mutable one (`mut var`): `push(value)`, `append(items)`,
`list += items`, `pop()`, `insert(at, value)`, `removeAt(index)`, `clear()` and
`list[index] = value`.

```chimera
function main()
{
    mut var scores := [72, 95, 88]
    scores.push(61)
    scores += [99, 80]
    var passed := scores.filter(score => score >= 80).sorted()
    print(passed)
    print("best {scores.max() ?? 0}, average {scores.sum() / scores.length}")
    print(["b", "a", "c"].sortBy(letter => letter).join(", "))
}
```

```output
[80, 88, 95, 99]
best 99, average 82
a, b, c
```

## Maps and sets

`Map<K, V>`, written `["a": 1, "b": 2]` (or `[:]` when empty), keeps its keys in the order
they were added. `map[key]` gives a `V?`; `map[key] = value` adds or replaces. Other members:
`length`, `isEmpty`, `get(key)`, `containsKey(key)`, `keys`, `values`, `remove(key)` and
`clear()`.

`Set<T>` holds each value once: `contains(value)`, `add(value)`, `remove(value)`,
`union(other)`, `intersection(other)`, `difference(other)`, `length`, `isEmpty` and `clear()`.

```chimera
function main()
{
    mut var counts: Map<string, int> = [:]
    for (word in "the cat and the hat".split(" "))
    {
        counts[word] = (counts[word] ?? 0) + 1
    }
    print(counts)
    print(counts.keys.length)
}
```

```output
["the": 2, "cat": 1, "and": 1, "hat": 1]
4
```

## Tuples, ranges and fixed-size arrays

A tuple groups values without naming a type: `(name, age)` has the type `(string, int)`, and
`var (name, age) := person` takes it apart. `0..<5` and `1..=5` are ranges of integers, for
`for` loops and slices; `toList()` gives their integers, and list methods such as `map`,
`filter` and `sum` work on them directly: `(1..=4).map(n => n * n)` is `[1, 4, 9, 16]`. `T[N]` is an array of exactly `N` elements stored in place, mostly for
C interop; `T[N].filled(value)` makes one.

## Members every struct and enum gets

When its fields allow it, every struct and enum has `==` and `!=`, hashing (so it can be a map
key or set element), `toString()`, `toJson()` and a static `fromJson(text)`, generated by the
compiler. Declaring a member with the same name replaces the generated one.

```chimera
struct Point
{
    x: int
    y: int
}

function main()
{
    var point := Point(x: 1, y: 2)
    var json := point.toJson()
    print(point)
    print(json)
    print(Point.fromJson(json) == point)
}
```

```output
Point(x: 1, y: 2)
{"x":1,"y":2}
true
```

## Core types and interfaces

`Error` is the interface everything thrown implements. `Comparable<T>`, `Equatable` and
`Hashable` describe types that can be ordered, compared and used as keys, for generic code.
`Task<T>` is a running task that `spawn` starts and `await` finishes, and `Outcome<T, E>` is
what `capture` gives back.
