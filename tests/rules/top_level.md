# The top level

Variables outside functions, and what a program needs (4.4 to 4.6).

## Top-level variables

Their values are worked out while compiling, so they can't depend on what runs (4.5).

```chimera shared
...

function main()
{ }
```

```chimera each
var first := second // error CHI0007: initializer for `first` is part of a cycle
var second := first

mut var source: int = 1
var copy := source
// error CHI0007: a top-level initializer must be a compile-time constant; calls and mutable variables aren't allowed

function answer(): int => 42
var value := answer() // error CHI0007: a top-level initializer must be a compile-time…
```

A plain object can only be used by one task, so it can't be where every task can use it (14.6).

```chimera
class Box
{
    value: int
}

mut var box: Box? = null
// error CHI0035: a top-level `mut var` can't hold a plain class instance, because other tasks could use it at the same time

function main()
{ }
```

References that are always `null` can be compared.

```chimera
class Node
{
    value: int
}

var first: Node? = null
var same := first === first
var differs := first !== null

function main()
{
    print(same)
    print(differs)
}
```

## Names

Each is declared once: at the top level, and in a function and the blocks around (5.5).

```chimera shared
function main()
{
    ...
}
```

```chimera each
var x := 1
if (true)
{
    var x := 2 // error CHI0030: a local or parameter named `x` is already in scope
}
```

```chimera
function main()
{ }

function main() // error CHI0008: the name `main` is declared more than once
{ }
```

## Tasks

What is given to a task can be used there, and a task stays in the function that started it (17.3, 17.4). [What can be
sent](sending.md) and [what can hold a task](task_values.md) have pages of their own.

```chimera
class Box
{
    mut value: int = 0
}

function use(box: Box)
{ }

function main()
{
    var task := spawn use(Box()) // error CHI0017: a `Box` can't be sent to another task
    await task
}
```

```chimera
function work(): int => 1

function start(): Task<int> // error CHI0018: a task can't be returned, because it would outlive the function that started it
{
    return spawn work()
}

function main()
{ }
```
