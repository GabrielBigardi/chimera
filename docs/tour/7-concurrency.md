# 7. Concurrency

## Tasks

`spawn` starts a call running alongside the current code and gives back a `Task<T>` at once;
`await` waits for it and gives its result. There's no `async` keyword: any function can be
spawned, and any function can wait.

```chimera
import std.time

function slowSquare(value: int): int
{
    time.sleep(1000)
    return value * value
}

function main()
{
    var watch := time.stopwatch()
    var first := spawn slowSquare(3)
    var second := spawn slowSquare(4)
    var total := await first + await second
    print(total)
    print("in parallel: {watch.seconds < 2}")
}
```

```output
25
in parallel: true
```

Both calls sleep at the same time, so the whole thing takes about one second, not two.
Waiting, for a task, a sleep, the network or a file, blocks only the task that waits.

## Tasks don't outlive their function

A function waits for every task it started before it returns, so tasks can't leak or run on in
the background unseen. That also means you can start many and collect them:

```chimera
import std.time

function fetch(page: int): string
{
    time.sleep(10 * (4 - page))
    return "page {page}"
}

function main()
{
    mut var tasks: Task<string>[] = []
    for (page in 1..=3)
    {
        tasks.push(spawn fetch(page))
    }
    for (task in tasks)
    {
        print(await task)
    }
}
```

```output
page 1
page 2
page 3
```

The pages finish in reverse order, but the results come out in the order they were awaited.

A `Task` can be kept in a list, as here, or in a struct, tuple or enum. It can't be returned or stored
anywhere that outlives the function, so a class can't have one in a field, and a value that holds one
can't be used as an interface value.

A lambda waits for its tasks too, so `pages.map(page => spawn fetch(page))` would fetch the pages one
after another. The compiler refuses it: start the tasks in a loop, as above.

## Errors in tasks

An error thrown inside a task is kept, and `await` throws it in the task that waits, so `try`
works across tasks as anywhere else:

```chimera
enum FetchError impl Error
{
    NotFound(page: int)
}

function fetch(page: int): string
{
    if (page == 2)
    {
        throw FetchError.NotFound(page)
    }
    return "page {page}"
}

function main()
{
    var good := spawn fetch(1)
    var bad := spawn fetch(2)
    print(await good)
    try
    {
        print(await bad)
    }
    catch (error: FetchError)
    {
        print("failed: {error}")
    }
}
```

```output
page 1
failed: NotFound(page: 2)
```

If nothing awaits a task that failed, its error is thrown when the function that spawned it ends. So
put the `await` in the `try`, not only the `spawn`.

A function can also await a task that it's given. The task's errors then come out of the call, so a
`catch` around `waitFor(bad)` works just the same.

## Channels

A `sync.Channel<T>` is a queue for tasks to pass values along in order. `receive()` waits for the
next value, and gives `null` once the channel is closed and empty:

```chimera
import std.sync

function produce(output: sync.Channel<int>)
{
    defer output.close()
    for (value in 1..=4)
    {
        output.send(value)
    }
}

function square(input: sync.Channel<int>, output: sync.Channel<int>)
{
    defer output.close()
    mut var value := input.receive()
    while (value != null)
    {
        output.send(value * value)
        value = input.receive()
    }
}

function main()
{
    var numbers := sync.Channel<int>()
    var squares := sync.Channel<int>()
    var producing := spawn produce(numbers)
    var squaring := spawn square(numbers, squares)
    mut var total := 0
    mut var next := squares.receive()
    while (next != null)
    {
        total += next
        next = squares.receive()
    }
    print(total)
    await producing
    await squaring
}
```

```output
30
```

Copies of a channel share the same queue, which is how both tasks use it. Each value goes to one
task, so several tasks can also take their work from one channel. Close a channel when nothing more
will come, with `defer` as above so that it's never forgotten: a task that still waits for a value
keeps its program from ending, and once every task waits, the program stops with a deadlock message.

## Sharing state

Values given to a task are copied, so tasks don't share them by accident. For state they do
share, there are two tools.

**Top-level `mut var`s** can be used from any task, and each statement that uses them is one safe
step: `count += 1` from a hundred tasks adds up exactly. An update that takes several statements
goes in a `lock` block:

```chimera
mut var tickets := 3

function buy(): bool
{
    lock (tickets)
    {
        if (tickets == 0)
        {
            return false
        }
        tickets -= 1
    }
    return true
}

function main()
{
    mut var buyers: Task<bool>[] = []
    for (_ in 1..=5)
    {
        buyers.push(spawn buy())
    }
    mut var sold := 0
    for (buyer in buyers)
    {
        if (await buyer)
        {
            sold += 1
        }
    }
    print("sold {sold}, left {tickets}")
}
```

```output
sold 3, left 0
```

The compiler warns when a function reads one of these variables in one statement and writes it in
a later one outside a `lock`, since another task could change it in between.

**A `shared class`** is an object tasks can share: each method call holds the object's own lock,
so one task uses it at a time.

```chimera
shared class Tally
{
    mut counts: Map<string, int> = [:]

    record(word: string)
    {
        counts[word] = (counts[word] ?? 0) + 1
    }
}

function count(tally: Tally, words: string[])
{
    for (word in words)
    {
        tally.record(word)
    }
}

function main()
{
    var tally := Tally()
    var first := spawn count(tally, ["a", "b", "a"])
    var second := spawn count(tally, ["b", "a"])
    await first
    await second
    print(tally.counts["a"] ?? 0)
    print(tally.counts["b"] ?? 0)
}
```

```output
3
2
```

A plain `class` can't be passed to a task at all; the compiler says so. That goes for a function that uses
one, too, and for an object used through an interface. A handler for `http.Server.serve` runs in a task for
each connection, for example, so what it counts belongs in a `shared class`.

## How tasks run

Only one task runs Chimera code at a time: a task hands over when it waits. So there are no data
races inside Chimera code, and a waiting task costs no processor time, while C code, file and network
operations and sleeping really do run in parallel. Tasks are cheap to start, and one that never waits
doesn't need a thread of its own, so a program can have a hundred thousand of them. One that waits in
the middle keeps an operating-system thread until it's done. If every task ends up waiting on another, the runtime stops the program with a deadlock
message instead of hanging.

Next: [Packages and tools](8-packages.md).
