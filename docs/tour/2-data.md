# 2. Data

## Structs

A struct groups named fields. Fields can have defaults; an optional field (`string?`) starts as
`null`.

```chimera
struct Book
{
    title: string
    author: string
    pages: int = 0
    series: string?
}

function main()
{
    var dune := Book(title: "Dune", author: "Frank Herbert", pages: 412)
    var short: Book = { title: "Notes", author: "Me" }
    print(dune)
    print("{short.title} has {short.pages} pages")
}
```

```output
Book(title: "Dune", author: "Frank Herbert", pages: 412, series: null)
Notes has 0 pages
```

Every struct gets a constructor with one parameter per field, and an *object literal*,
`{ field: value }`, builds one wherever the type is known. There's no `new`. Structs also get
`==`, `toString()` and JSON conversion for free (more at the end of this chapter).

### Structs are values

Assigning a struct, passing it or putting it in a list makes a copy, and changing the copy leaves
the original alone. Copies are cheap: large parts such as strings and lists are shared until one
side changes.

```chimera
struct Point
{
    x: int
    y: int
}

function main()
{
    var origin := Point(x: 0, y: 0)
    mut var moved := origin
    moved.x = 5
    print("{origin.x} {moved.x}")
    var shifted := origin with { y: 3 }
    print(shifted)
}
```

```output
0 5
Point(x: 0, y: 3)
```

A field can change exactly when the variable holding the struct can: `moved` is a `mut var`,
`origin` isn't. `value with { field: new }` makes a copy with some fields changed.

### Methods and properties

Methods go inside the struct, without a keyword. Inside them, fields are used by name. A method
that changes the struct is marked `mut`, and can only be called on a mutable value. A *computed
property* (`name: Type => expression`) is read like a field.

```chimera
struct Account
{
    owner: string
    balance: int = 0

    isEmpty: bool => balance == 0

    describe(): string => "{owner}: {balance}"

    mut deposit(amount: int)
    {
        balance += amount
    }

    static opening(owner: string): Account => Account(owner: owner, balance: 10)
}

function main()
{
    mut var account := Account.opening("Ada")
    account.deposit(25)
    print(account.describe())
    print(account.isEmpty)
}
```

```output
Ada: 35
false
```

`static` members belong to the type itself, and are called on it: `Account.opening("Ada")`. A
member marked `private` can only be used in the module that declares the type.

## Enums

An enum value is exactly one of its cases. Cases can carry data:

```chimera
enum Shape
{
    Circle(radius: float)
    Rectangle(width: float, height: float)
    Point

    area: float => switch (this)
    {
        .Circle(radius) => 3.14159 * radius * radius
        .Rectangle(width, height) => width * height
        .Point => 0.0
    }
}

function main()
{
    var shapes: Shape[] = [.Circle(1.0), .Rectangle(width: 2.0, height: 3.0), .Point]
    for (shape in shapes)
    {
        print("{shape}: {shape.area.format(decimals: 2)}")
    }
}
```

```output
Circle(radius: 1.0): 3.14
Rectangle(width: 2.0, height: 3.0): 6.00
Point: 0.00
```

`.Circle(1.0)` is short for `Shape.Circle(1.0)`: the leading dot works wherever the type is
known. `switch` looks inside cases and must cover all of them; [chapter 3](3-patterns.md) is
about it. Enums without data can be compared with `<` in the order they're declared, so a
`Priority` with `Low`, `Medium` and `High` sorts as you'd expect.

## Optionals

`T?` holds a `T` or `null`. The compiler won't let you use one as a `T` until you've checked:

```chimera
struct User
{
    name: string
    nickname: string?
}

function greeting(user: User): string
{
    if (user.nickname != null)
    {
        return "Hey, {user.nickname}!"
    }
    return "Hello, {user.name}."
}

function main()
{
    var ada := User(name: "Ada", nickname: "Countess")
    var grace := User(name: "Grace", nickname: null)
    print(greeting(ada))
    print(greeting(grace))
    print(grace.nickname ?? "no nickname")
    print(grace.nickname?.length ?? 0)
}
```

```output
Hey, Countess!
Hello, Grace.
no nickname
0
```

After `if (value != null)`, `value` is known to hold something. `a ?? b` gives `b` when `a` is
`null`, and `value?.member` reads a member only when there's a value, giving `null` otherwise.

## Lists, maps and sets

```chimera
function main()
{
    mut var queue: string[] = ["wash", "dry"]
    queue.push("fold")
    queue += ["iron"]
    print("{queue.length} jobs, first {queue[0]}, last {queue.last ?? "none"}")

    mut var stock: Map<string, int> = ["apples": 3]
    stock["pears"] = 5
    stock["apples"] = (stock["apples"] ?? 0) + 1
    for ((fruit, count) in stock)
    {
        print("{fruit}: {count}")
    }

    mut var seen: Set<string> = []
    for (word in ["a", "b", "a"])
    {
        seen.add(word)
    }
    print(seen)
}
```

```output
4 jobs, first wash, last iron
apples: 4
pears: 5
["a", "b"]
```

Lists, maps and sets are values too, so they can only change through a `mut var`. A map gives
`V?` when you read a key, since the key may be missing, and keeps keys in the order they were
added. `[]` and `[:]` need their type written, since an empty literal can't tell. Lists have
`filter`, `map`, `sortBy`, `reduce` and more; see the [built-in types](../api/builtins.md#lists).

## Tuples

A tuple groups a few values without declaring a type, which suits returning more than one thing:

```chimera
function divide(total: int, by: int): (int, int) => (total / by, total % by)

function main()
{
    var (quotient, remainder) := divide(17, 5)
    print("{quotient} remainder {remainder}")
    var pair := divide(9, 2)
    print(pair)
}
```

```output
3 remainder 2
(4, 1)
```

`(a, b) = ...` assigns a tuple to variables that already exist. The tuple is worked out before
anything is assigned, so this swaps:

```chimera
function main()
{
    mut var first := "left"
    mut var second := "right"
    (first, second) = (second, first)
    print("{first} {second}")
}
```

```output
right left
```

Labels name a tuple's elements, so they can be read by name as well as by destructuring:

```chimera
function bounds(values: int[]): (low: int, high: int) =>
    (low: values.min() ?? 0, high: values.max() ?? 0)

function main()
{
    var range := bounds([4, 1, 9])
    print("{range.low} to {range.high}")
}
```

```output
1 to 9
```

## For free: equality, printing and JSON

Structs and enums get `==`, hashing (so they can be map keys and set elements), `toString()`,
`toJson()` and a static `fromJson(text)`:

```chimera
enum Status
{
    Open
    Doing(progress: int)
    Done
}

struct Task
{
    title: string
    status: Status = .Open
}

function main()
{
    var task := Task(title: "Write docs", status: .Doing(50))
    var json := task.toJson()
    print(json)
    var back := Task.fromJson(json)
    print(back == task)
}
```

```output
{"title":"Write docs","status":{"case":"Doing","progress":50}}
true
```

`fromJson` throws a `JsonError` when the text doesn't fit the type; here `main` lets it end the
program, which the compiler notes. [Chapter 5](5-errors.md) is about errors.

Next: [Patterns](3-patterns.md).
