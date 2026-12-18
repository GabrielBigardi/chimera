# 1. Basics

## Programs

A program starts at `main`. Nothing runs outside a function: the top level of a file holds
declarations only.

```chimera
// A line comment.
/* A block comment. /* They nest. */ */

/// A doc comment describes the declaration below it, and `chi doc` turns it into documentation.
function main()
{
    print("Hello!")
}
```

```output
Hello!
```

Statements end at the end of the line; there are no semicolons. Braces that open a scope go on
their own line, and they're required even around a single statement. `chi fmt` writes everything
in this one style, so you never have to think about it.

## Variables

`var` declares a variable that never changes, and `mut var` one that can. `:=` lets the compiler
work out the type; `: Type =` writes it out.

```chimera
function main()
{
    var greeting := "hi"
    var limit: int = 3
    mut var count := 0
    count += 1
    count *= limit
    print("{greeting} {count}")
}
```

```output
hi 3
```

There's no `++`: write `count += 1`. Assigning to a `var` is an error the compiler explains, and so
is `var x = 0`, which needs `:=`.

## Basic types

| Type | Values |
|---|---|
| `int` | 64-bit integers: `42`, `1_000_000`, `0xff`, `0b1010` |
| `float` | 64-bit floating point: `3.14`, `1e-9` |
| `bool` | `true` and `false` |
| `char` | one Unicode character: `'a'`, `'é'` |
| `string` | UTF-8 text: `"hello"` |

Integer arithmetic that overflows stops the program with a message (a *trap*) instead of quietly
wrapping around, and so does dividing by zero. Numbers don't convert to other number types on
their own; `as` converts, and checks that the value fits:

```chimera
function main()
{
    var items := 7
    var people := 2
    print(items / people)
    print(items % people)
    print(items as float / people as float)
    var small := 200 as u8
    print(small)
}
```

```output
3
1
3.5
200
```

`300 as u8` would trap, since 300 doesn't fit in a byte. `as` converts a list of numbers too,
element by element: `readings as f32[]`.

## Strings

`{expression}` inside a string puts the value there. `\n`, `\t`, `\"` and `\\` are the usual
escapes, and braces that are just braces are written `\{` and `\}`. A raw string, between
`"""`, keeps everything as written:

```chimera
function main()
{
    var name := "Ada"
    var year := 1815
    print("{name} was born in {year}, {2026 - year} years ago.")
    print("Braces need escapes: \{like this\}")
    print("""Raw: C:\Users\{name}""")
    var poem := """
        Roses are red,
          violets are blue.
        """
    print(poem)
}
```

```output
Ada was born in 1815, 211 years ago.
Braces need escapes: {like this}
Raw: C:\Users\{name}
Roses are red,
  violets are blue.
```

A raw string over several lines drops the indentation of its closing `"""`. Strings have
methods such as `length`, `toUpper()`, `split(separator)`, `contains(text)` and `trim()`; the
[built-in types](../api/builtins.md#strings) lists them all.

## Functions

```chimera
function square(value: int): int
{
    return value * value
}

// A body that is one expression can use `=>`.
function cube(value: int): int => value * square(value)

// Parameters can have defaults, and calls can name their arguments.
function greet(name: string, greeting: string = "Hello", excited: bool = false): string
{
    var mark := excited ? "!" : "."
    return "{greeting}, {name}{mark}"
}

function main()
{
    print(cube(3))
    print(greet("Ada"))
    print(greet("Grace", excited: true))
    print(greet(greeting: "Hi", name: "Linus"))
}
```

```output
27
Hello, Ada.
Hello, Grace!
Hi, Linus.
```

Parameter types are always written. A function with no return type returns nothing. There's no
overloading: one name, one function, with defaults and named arguments for the variations.

Parameters can't change, but a `mut` parameter lets a function change the caller's variable.
The caller writes `mut` too, so you can see where things change:

```chimera
function addBonus(mut score: int, bonus: int)
{
    score += bonus
}

function main()
{
    mut var score := 10
    addBonus(mut score, 5)
    print(score)
}
```

```output
15
```

## Making decisions

Conditions go in parentheses and must be `bool`s: there's no "truthiness", so `if (count)`
doesn't compile, and neither does `if (x = 5)`.

```chimera
function describe(temperature: int): string
{
    if (temperature > 30)
    {
        return "hot"
    }
    else if (temperature < 10)
    {
        return "cold"
    }
    return "mild"
}

function main()
{
    for (temperature in [35, 20, 5])
    {
        var label := temperature >= 0 ? describe(temperature) : "freezing"
        print("{temperature}: {label}")
    }
}
```

```output
35: hot
20: mild
5: cold
```

`&&`, `||` and `!` combine conditions, and `condition ? a : b` picks a value. For choosing among
many cases, `switch` ([chapter 3](3-patterns.md)) is usually clearer.

## Loops

`for` goes through anything with elements: lists, ranges, maps, sets and text's characters.
`0..<3` is 0, 1 and 2; `1..=3` is 1, 2 and 3. A second name gets the index.

```chimera
function main()
{
    for (index in 0..<3)
    {
        print(index)
    }
    for (planet, position in ["Mercury", "Venus", "Earth"])
    {
        print("{position + 1}. {planet}")
    }
    mut var countdown := 3
    while (countdown > 0)
    {
        print("{countdown}...")
        countdown -= 1
    }
}
```

```output
0
1
2
1. Mercury
2. Venus
3. Earth
3...
2...
1...
```

`break` leaves a loop and `continue` skips to its next round. A label lets an inner loop leave
an outer one:

```chimera
function main()
{
    var grid := [[1, 2, 3], [4, 0, 6], [7, 8, 9]]
    search: for (row, y in grid)
    {
        for (cell, x in row)
        {
            if (cell == 0)
            {
                print("found 0 at {x}, {y}")
                break search
            }
        }
    }
}
```

```output
found 0 at 1, 1
```

`do { ... } while (condition)` runs its body at least once.

## Top-level variables

At the top level, `var` declares a constant whose value the compiler knows, and `mut var` a
variable the whole module shares. Even when several tasks use one at the same time, each
statement that uses it is safe ([chapter 7](7-concurrency.md)).

```chimera
var appName := "Counter"
mut var clicks := 0

function click()
{
    clicks += 1
}

function main()
{
    click()
    click()
    print("{appName}: {clicks} clicks")
}
```

```output
Counter: 2 clicks
```

Next: [Data](2-data.md).
