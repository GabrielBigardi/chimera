# The lock of the variables that tasks share

In a program with tasks, a statement that uses a top-level `mut var` holds the lock of those variables while it uses
them (17.6).

```chimera shared
shared class Holder
{
    mut items: int[]
    mut total: int
}

mut var low := 1
mut var high := 2
mut var values := [0, 0]
mut var entries: Map<int, int> = [:]
mut var spare: int?[] = [null]
mut var holders: Holder[] = []

function next(): int
{
    low += 1
    return 0
}

function slow(): int => await spawn next()

function main()
{
    mut var local := [0, 0]
    var task := spawn next()
    ...
    print("{local} {await task}")
}
```

## A statement can't await while it holds the lock

A task that needs the lock could then never finish. The statement holds it while it finds the place it assigns to as
well.

```chimera each
values[await task] = low // error CHI0019: this statement waits for a task while it uses a protected variable

values[await task] = 1 // error CHI0019: this statement waits for a task while it uses a protected variable

values[await task] += 1 // error CHI0019: this statement waits for a task while it uses a protected variable

local[await task] = low // error CHI0019: this statement waits for a task while it uses a protected variable

local[await task] += low // error CHI0019: this statement waits for a task while it uses a protected variable

entries[await task] = 1 // error CHI0019: this statement waits for a task while it uses a protected variable

entries[await task] += 1 // error CHI0019: this statement waits for a task while it uses a protected variable

spare[await task] ??= 1 // error CHI0019: this statement waits for a task while it uses a protected variable
```

The place is in an object, but a protected variable is what leads to it.

```chimera each
holders[0].items[await task] = 1 // error CHI0019: this statement waits for a task while it uses a protected variable

holders[0].total = await task // error CHI0019: this statement waits for a task while it uses a protected variable

holders[await task].total += 1 // error CHI0019: this statement waits for a task while it uses a protected variable

(values[await task], _) = (1, 2) // error CHI0019: this statement waits for a task while it uses a protected variable

(low, values[await task]) = (1, 2) // error CHI0019: this statement waits for a task while it uses a protected variable

(low, _) = (await task, high) // error CHI0019: this statement waits for a task while it uses a protected variable
```

A tuple assignment takes the lock for its value only if the value uses a protected variable, and place by place if one
of them awaits.

```chimera each
local[await task] = 1

(low, values[0]) = (await task, 1)

(local[await task], low) = (1, 2)

(local[await task], _) = (low, 1)
```

## A call that waits

It stalls the tasks that need the lock, wherever it is in a statement that holds it.

```chimera each
low = slow() // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

values[slow()] = 1 // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

local[slow()] = low // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

entries[slow()] = 1 // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

spare[slow()] ??= 1 // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

holders[0].total = slow() // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

(values[slow()], _) = (1, 2) // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

(local[slow()], _) = (low, 1) // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

(local[slow()], low) = (1, 2) // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable

local[slow()] = 1

(low, _) = (slow(), 1)

(local[slow()], _) = (1, 2)

(local[slow()], local[await task]) = (low, 1)

(local[await task], local[slow()], low) = (1, 2, 3)
```

Receiving from a channel is such a call: the task that would send the value may need the lock.

```chimera whole
import std.sync

mut var total := 0

function add(values: sync.Channel<int>)
{
    total += values.receive() ?? 0 // warning CHI0303: `receive` can wait while this statement holds the lock of a protected variable
    var value := values.receive() ?? 0
    total += value
}

function main()
{
    var values := sync.Channel<int>()
    spawn add(values)
    values.send(1)
    values.send(2)
}
```

## A tuple assignment is one step

No other task can change a variable between its value and its places, unless a place awaits.

```chimera each
(low, high) = (high, low)

(low, high) = (high, low)
(low, high) = (high, low)

(values[0], values[1]) = (values[1], values[0])

(values[low], low) = (1, 2)

(local[await task], low) = (1, low + 1) // warning CHI0304: `low` is checked…

(local[await task], low, high) = (1, high, low) // warning CHI0304: `low` is checked…
// warning CHI0304: `high` is checked…

if (low > 1)
{
    (low, high) = (high, low) // warning CHI0304: `low` is checked…
}

(local[0], high) = (low, 1)
low = 3 // warning CHI0304: `low` is checked…
high = 4
```

## Other programs

```chimera whole
mut var total := 0

function work(): int => 1

function main()
{
    var task := spawn work()
    lock (total)
    {
        total += await task // error CHI0019: a task can't await while holding a protected variable's lock
    }
}
```

```chimera whole
mut var total := 0

function work(): int => 1

function main()
{
    var task := spawn work()
    total += await task // error CHI0019: this statement waits for a task while it uses a protected variable
}
```

A guard counts as reading the variable.

```chimera whole
mut var total: int = 0

function main()
{
    switch (1)
    {
        1 when total > 3 => total += 1
        // warning CHI0304: `total` is checked on line 7 and changed on line 7, and another task could change it in between
        _ => { }
    }
}
```
