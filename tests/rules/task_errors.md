# The errors of tasks

A task's errors come out where it's awaited: of the call that was given the task, when another function spawned it, or
of the function that spawned it, whatever `try` the `spawn` is in (17.5).

```chimera shared
enum Fault impl Error
{
    Missing
}

enum Snag impl Error
{
    Stuck
}

interface Waiter
{
    wait(task: Task<int>): int
}

struct Plain impl Waiter
{
    wait(task: Task<int>): int => await task
}

function risky(): int or Fault => throw Fault.Missing

function safe(): int => 1

function waitFor(task: Task<int>): int => await task

function waitWithContract(task: Task<int>): int or Snag => await task

function between(task: Task<int>): int => waitFor(task)

function all(tasks: Task<int>[]): int
{
    mut var sum := 0
    for (task in tasks)
    {
        sum += await task
    }
    return sum
}

function firstOf<T>(tasks: Task<T>[]): T => await tasks[0]

function apply<T>(action: (T) => int, value: T): int => action(value)

function add<T>(mut list: T[], item: T) => list.push(item)

function quiet(task: Task<int>): int
{
    try
    {
        return await task
    }
    catch
    {
        return 0
    }
}

function handled(task: Task<int>): int
{
    try
    {
        return await task
    }
    catch (error: Fault)
    {
        return error.message.length
    }
}

function quietly(action: () => int): int
{
    try
    {
        return action()
    }
    catch
    {
        return 0
    }
}

function started(action: () => int)
{
    try
    {
        spawn action()
    }
    catch
    { }
}

function dropped()
{
    try
    {
        spawn risky()
    }
    catch
    { }
}

function both(): int
{
    try
    {
        var first := spawn risky()
        var second := spawn risky()
        return (await first) + (await second)
    }
    catch
    {
        return 0
    }
}

function onTheSpot(): int
{
    try
    {
        return await spawn risky()
    }
    catch
    {
        return 0
    }
}

function fromDefault(task: Task<int> = spawn risky()): int
{
    try
    {
        return await task
    }
    catch
    {
        return 0
    }
}

...
```

## A function that waits for a task

Whoever is given a task and awaits it can throw what the task throws, however many functions are between.

```chimera shared
function main()
{
    var task := spawn risky()
    try
    {
        ...
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

```chimera each
print(waitWithContract(task))

print(waitFor(task))

print(between(task))

print(all([task]))

print(firstOf([task]))

print(Plain().wait(task))
```

The same goes for function values: what's called with the task, or passed to be called with it, awaits it.

```chimera each
print([task].map(waitFor))

print([task].map(given => await given))

print([task].map(given =>
{
    try
    {
        return await given
    }
    catch (inner: Fault)
    {
        return inner.message.length
    }
}))

print(apply(waitFor, task))

print(apply(given => await given, task))

print(apply(given => 1, task))
// shared error CHI0011: nothing in this `try` block can throw `Fault`
```

```chimera
function main()
{
    var action: (Task<int>) => int = given => await given
    var task := spawn risky()
    try
    {
        print(action(task))
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

```chimera
function main()
{
    function inner(given: Task<int>): int => await given
    var task := spawn risky()
    try
    {
        print(inner(task))
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

Any type could implement an interface, so a call through one can await the task.

```chimera
function use(waiter: Waiter)
{
    var task := spawn risky()
    try
    {
        print(waiter.wait(task))
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}

function main() => use(Plain())
```

```chimera
function use(waiter: Waiter)
{
    var task := spawn risky()
    defer waiter.wait(task) // error CHI0042: deferred code can throw `Fault`
}

function main() => use(Plain())
```

Only awaiting a task throws its errors, and only the function that has the task.

```chimera each
print(safe())
// shared error CHI0011: nothing in this `try` block can throw `Fault`
```

```chimera
function use(task: Task<int>): int
{
    try
    {
        print(safe())
    }
    catch (error: Fault) // error CHI0011: nothing in this `try` block can throw `Fault`
    {
        print(error.message)
    }
    return await task
}

function main() => print(use(spawn risky()))
```

```chimera
function use(task: Task<int>): int
{
    try
    {
        return await task
    }
    catch (error: Fault) // warning CHI0302: variable `error` isn't used
    {
        return 1
    }
    catch (error: Snag) // warning CHI0302: variable `error` isn't used
    {
        return 2
    }
    catch
    {
        return 3
    }
}

function main() => print(use(spawn risky()))
```

## Contracts

A contract covers what the function throws itself, not what a task that it was given does.

```chimera
function use(task: Task<int>): int or Snag => (await task) + risky()
// error CHI0013: function `use` can throw an error outside its contract

function main() => print(use(spawn safe()))
```

```chimera
function use(): int or Snag => waitFor(spawn risky()) // error CHI0013: function `use` can throw an error outside its contract

function main() => print(use())
```

```chimera
function use(task: Task<int>): int or Snag => waitFor(task)

function main() => print(use(spawn risky()))
```

## Deferred code

It can't let the task's errors out, but it can call what catches all of them.

```chimera shared
function main()
{
    var task := spawn risky()
    ...
}
```

```chimera each
defer await task // error CHI0042: deferred code can throw `Fault`

defer waitFor(task) // error CHI0042: deferred code can throw `Fault`

defer handled(task) // error CHI0042: deferred code can throw `Fault`

defer quiet(task)
```

```chimera
function main()
{
    defer quietly(risky)
}
```

```chimera
function main()
{
    defer started(risky) // error CHI0042: deferred code can throw `Fault`
}
```

## A `try` around a `spawn`

It doesn't catch what the task throws unless the task is awaited there, and an error that nobody awaited comes out
once the function ends. Only awaiting it on the spot is sure to prevent that.

```chimera shared
function main()
{
    var task := spawn risky()
    ...
}
```

```chimera each
defer dropped() // error CHI0042: deferred code can throw `Fault`

defer both() // error CHI0042: deferred code can throw `Fault`

defer onTheSpot()

defer fromDefault() // error CHI0042: deferred code can throw `Fault`
```

```chimera shared
function main()
{
    try
    {
        ...
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

```chimera each
dropped()

print(both())

print(onTheSpot())
// shared error CHI0011: nothing in this `try` block can throw `Fault`

spawn risky()
// shared error CHI0011: nothing in this `try` block can throw `Fault`
// help: `await` the task in the `try` block; a spawned call's error is thrown there, or when the function ends

var task := spawn risky()
print(safe())
// shared error CHI0011: nothing in this `try` block can throw `Fault`

spawn started(risky)
// shared error CHI0011: nothing in this `try` block can throw `Fault`

var task := spawn risky()
print(await task)

print(await spawn risky())

print(await spawn safe())
// shared error CHI0011: nothing in this `try` block can throw `Fault`

var task := spawn risky()
print(await spawn safe())
// shared error CHI0011: nothing in this `try` block can throw `Fault`
```

The help says where the error does come out.

```chimera each
var task := spawn both()
// shared error CHI0011: nothing in this `try` block can throw `Fault`
// help: `await` the task in the `try` block; a spawned call's error is thrown there, or when the function ends

spawn safe()
// shared error CHI0011: nothing in this `try` block can throw `Fault`
// help: remove this `catch`; the code in the `try` block can't fail
```

The arguments of a spawned call are worked out before the task starts, so their errors are thrown there.

```chimera
function main()
{
    try
    {
        spawn print2(risky())
    }
    catch (error: Snag) // error CHI0011: nothing in this `try` block can throw `Snag`
    {
        print(1)
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}

function print2(value: int) => print(value)
```

```chimera
function main()
{
    try
    {
        spawn print2(risky())
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}

function print2(value: int) => print(value)
```

```chimera
function use(): int or Snag // error CHI0013: function `use` can throw an error outside its contract
{
    try
    {
        var task := spawn risky()
        return await task
    }
    catch
    {
        return 0
    }
}

function main() => print(use())
```

```chimera
function use(): int or Snag
{
    try
    {
        return await spawn risky()
    }
    catch
    {
        return 0
    }
}

function main() => print(use())
```

Deferred code can start a task: its error is thrown after that code, when the function ends.

```chimera
function main()
{
    defer spawn risky()
}
```

```chimera
function use()
{
    defer spawn risky()
}

function main()
{
    defer use() // error CHI0042: deferred code can throw `Fault`
}
```

## A task can't be left with the caller

One that the caller gave can, but not one that was spawned here.

```chimera shared
function start(mut tasks: Task<int>[], given: Task<int>)
{
    ...
}

function main()
{ }
```

```chimera each
tasks.push(spawn safe())
// error CHI0018: a task can't be kept in `tasks`, which the caller passed, because it would outlive the function that started it

var own := spawn safe()
tasks.insert(0, own) // error CHI0018: a task can't be kept in `tasks`, which the caller…

tasks = [given, spawn safe()] // error CHI0018: a task can't be kept in `tasks`, which the caller…

tasks = [spawn safe()] // error CHI0018: a task can't be kept in `tasks`, which the caller…
tasks.push(spawn safe())

tasks[0] = spawn safe() // error CHI0018: a task can't be kept in `tasks`, which the caller…

add(mut tasks, spawn safe()) // error CHI0018: a task can't be kept in `tasks`, which the caller…
```

```chimera
function start<T>(mut tasks: Task<T>[], work: () => T) => tasks.push(spawn work())
// error CHI0018: a task can't be kept in `tasks`, which the caller…

function main()
{ }
```

```chimera
function start(mut found: int[]) => found.push(await spawn safe())

function main()
{ }
```

```chimera each
var own := spawn safe()
tasks.push(given)
add(mut tasks, given)
tasks = tasks.filter(task => await task > 0)
tasks.clear()
tasks = []
mut var mine: Task<int>[] = []
mine.push(own)
add(mut mine, spawn safe())
print(all(mine))
```
