# What generic functions send to tasks

Only what a task can use can be sent to one (17.4). In a generic function, only its copies show whether that's so.

```chimera shared
interface Waits
{
    wait(): int
    twice(): int => wait() * 2
}

class Node impl Waits, Comparable<Node>
{
    mut value: int = 1
    wait(): int => value
    compareTo(other: Node): int => value - other.value
}

shared class Safe impl Waits
{
    mut value: int = 1
    wait(): int => value
}

struct Plain impl Waits, Comparable<Plain>
{
    value: int = 1
    wait(): int => value
    compareTo(other: Plain): int => value - other.value
}

enum Level
{
    Low
    High
}

struct Box<T>
{
    value: T
    size(): int => 1
    start(): int => await spawn size()
}

function use<T>(value: T): int => 1

function both<T>(first: int, second: T): int => first

function direct<T>(value: T): int => await spawn use(value)

function list<T>(value: T): int => await spawn use([value])

function boxed<T>(value: T): int => await spawn use(Box(value: value))

function second<T>(value: T): int => await spawn both(1, value)

function member<T impl Waits>(value: T): int => await spawn value.wait()

function inherited<T impl Waits>(value: T): int => await spawn value.twice()

function compared<T impl Comparable<T>>(first: T, second: T): int =>
    await spawn first.compareTo(second)

function through<T>(value: T): int => direct(value)

function inLambda<T>(value: T): int => [value].map(item => await spawn use(item))[0]

function result<T>(value: T, make: (int) => T): int
{
    var task := spawn both(1, 2)
    return use(make(await task)) + use(value)
}

...
```

## Directly

A plain object can only be used by the task that made it, whatever is around it.

```chimera shared
function main()
{
    ...
}
```

```chimera each
print(direct(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(list(Node()))
// shared error CHI0017: a `Node[]` can't be sent to another task

print(boxed(Node()))
// shared error CHI0017: a `Box<Node>` can't be sent to another task

print(second(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(direct<Node?>(null))
// shared error CHI0017: a `Node?` can't be sent to another task

print(direct((1, Node())))
// shared error CHI0017: a `(int, Node)` can't be sent to another task
```

A member's receiver is sent too, also when the interface implements the member itself.

```chimera each
print(member(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(inherited(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(Box(value: Node()).start())
// shared error CHI0017: a `Box<Node>` can't be sent to another task
```

Through another generic function, and in a lambda.

```chimera each
print(through(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(inLambda(Node()))
// shared error CHI0017: a `Node` can't be sent to another task

print(direct(spawn use(1)))
// shared error CHI0017: a `Task<int>` can't be sent to another task
```

## What can be sent

Values and shared objects can, and what isn't sent can be anything.

```chimera shared
function main()
{
    ...
}
```

```chimera each
print(direct(1) + list("a") + boxed([1]) + second(Plain()) + direct<int?>(null) + through(Plain()) + inLambda(2))

print(direct(Safe()) + list(Safe()) + boxed(Safe()) + second(Safe()) + through(Safe()) + inLambda(Safe()))

print(member(Plain()) + inherited(Plain()) + member(Safe()) + inherited(Safe()) + Box(value: Safe()).start())

print(use(Node()) + both(1, Node()) + result(Node(), n => Node(value: n)))
```

Built-in types are comparable without a function for it, which there's then no call to.

```chimera each
print(compared(1, 2))

print(compared(
    "a",
    "b",
) + compared(1.5, 2) + compared('a', 'b') + compared(Level.Low, Level.High))

print(compared(Plain(), Plain(value: 2)))

print(compared(Node(), Node()))
// shared error CHI0017: a `Node` can't be sent to another task
// shared error CHI0017: a `Node` can't be sent to another task
```
