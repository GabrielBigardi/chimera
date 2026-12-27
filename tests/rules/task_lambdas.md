# Lambdas and tasks

A lambda waits for the tasks that it spawns, so it can't return one, but it can return a task that it was given and
await its own (17.3).

```chimera shared
enum Fault impl Error
{
    Missing
}

struct Held
{
    name: string
    task: Task<int>
}

struct Late
{
    task: Task<int> = spawn safe()
}

struct Starter
{
    start: () => Task<int>
}

enum Job
{
    Idle
    Running(task: Task<int>)
}

function risky(name: string): int or Fault => name == "" ? throw Fault.Missing : name.length

function size(name: string): int => name.length

function safe(): int => 1

function apply<T>(action: () => T): T => action()

function each(tasks: Task<int>[], change: (Task<int>) => Task<int>): int
{
    mut var sum := 0
    for (task in tasks)
    {
        sum += await change(task)
    }
    return sum
}

...
```

## What a lambda returns

It can't be a task that the lambda spawned, or anything around it.

```chimera shared
function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    ...
    print(tasks.length)
}
```

```chimera each
var started := names.map(name => spawn size(name))
// error CHI0018: a lambda can't return a task that it spawned, because it waits for the task first, so the calls would run one after another
for (task in started)
{
    print(await task)
}

names.map(name => spawn size(name)) // error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => [spawn size(name)]).length) // error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => (name, spawn size(name))).length) // error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => [name: spawn size(name)]).length) // error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => Held(name: name, task: spawn size(name))).length)
// error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => Job.Running(spawn size(name))).length)
// error CHI0018: a lambda can't return a task that it spawned, because…

print(names.map(name => Late()).length) // error CHI0018: a lambda can't return a task that it spawned, because…

print(tasks.map(task => Held(name: "", task: task) with { task: spawn safe() }).length)
// error CHI0018: a lambda can't return a task that it spawned, because…
```

```chimera
function compared<T impl Comparable<T>>(left: T, right: T): int =>
    await apply(() => spawn left.compareTo(right)) // error CHI0018: a lambda can't return a task that it spawned, because…

function main()
{ }
```

The error is at the returned value, and the help shows the loop to write.

```chimera each
var started := names.map(name => Held(name: name, task: spawn size(name)))
// error CHI0018: a lambda can't return a task that it spawned, because it waits for the task first, so the calls would run one after another
// help: spawn the calls in a loop, as in `for (item in items) { tasks.push(spawn work(item)) }`, or `await` the task in the lambda
print(started.length)
```

Whichever way it is returned.

```chimera each
var started := names.map(name =>
{
    var task := spawn size(name)
    return task // error CHI0018: a lambda can't return a task that it spawned, because…
})
print(started.length)

var started := names.map(name =>
{
    mut var own: Task<int>[] = []
    own.push(spawn size(name))
    return own // error CHI0018: a lambda can't return a task that it spawned, because…
})
print(started.length)

var kept := tasks.map(task =>
{
    if (await task > 1)
    {
        return task
    }
    return spawn safe() // error CHI0018: a lambda can't return a task that it spawned, because…
})
print(kept.length)

var kept := tasks.map(task => await task > 1 ? task : spawn safe())
// error CHI0018: a lambda can't return a task that it spawned, because…
print(kept.length)

var kept := tasks.map(task => switch (await task) // error CHI0018: a lambda can't return a task that it spawned, because…
{
    1 => task
    _ => spawn safe()
})
print(kept.length)
```

Whatever the lambda is for.

```chimera each
var start := (name: string) => spawn size(name) // error CHI0018: a lambda can't return a task that it spawned, because…
print(await start("a") + await start("b"))

var start: () => Task<int> = () => spawn safe() // error CHI0018: a lambda can't return a task that it spawned, because…
print(await start())

var starter := Starter(start: () => spawn safe()) // error CHI0018: a lambda can't return a task that it spawned, because…
var start := starter.start
print(await start())

print(await apply(() => spawn safe())) // error CHI0018: a lambda can't return a task that it spawned, because…

print(each(tasks, task => spawn safe())) // error CHI0018: a lambda can't return a task that it spawned, because…

var outer := () => () => spawn safe() // error CHI0018: a lambda can't return a task that it spawned, because…
print(await outer()())
```

```chimera
function startAll<T>(items: T[], work: (T) => int): int =>
    items.map(item => spawn work(item)).length // error CHI0018: a lambda can't return a task that it spawned, because…

function main()
{ }
```

This comes before the errors, which can't be right if a task gets out: neither of these is about the `catch`, and the
last would throw from the deferred call.

```chimera each
var started := names.map(name => spawn risky(name)) // error CHI0018: a lambda can't return a task that it spawned, because…
try
{
    print(await started[0])
}
catch (error: Fault)
{
    print(error.message)
}

try
{
    names.map(name => spawn risky(name)) // error CHI0018: a lambda can't return a task that it spawned, because…
}
catch (error: Fault)
{
    print(error.message)
}
```

```chimera
function start(names: string[]): int
{
    mut var tasks: Task<int>[] = []
    try
    {
        tasks = names.map(name =>
        {
            var task := spawn risky(name)
            try
            {
                print(await task)
            }
            catch
            { }
            return task // error CHI0018: a lambda can't return a task that it spawned, because…
        })
    }
    catch
    { }
    return await tasks[0]
}

function main()
{
    defer start([""])
}
```

A local variable could hold either, if the lambda spawns something.

```chimera each
print(each(tasks, task =>
{
    spawn safe()
    var same := task
    return same // error CHI0018: a lambda can't return a task that it spawned, because…
}))
```

## Other functions

Functions with names can't return any task, and nothing can capture one.

```chimera shared
function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    ...
    print(tasks.length)
}
```

```chimera each
function start(name: string): Task<int> => spawn size(name)
// error CHI0018: a task can't be returned, because it would outlive the function that started it
print(await start("a"))

function same(task: Task<int>): Task<int> => task // error CHI0018: a task can't be returned, because it would outlive the…
print(await same(tasks[0]))

print(await apply(() => tasks[0]))
// error CHI0018: a lambda can't capture task `tasks`, because the task could outlive the function that started it
```

## What a lambda can return

Tasks that it was given.

```chimera shared
function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    ...
    print(tasks.length)
}
```

```chimera each
var same := tasks.map(task => task)
print(await same[0])

print(tasks.filter(task => await task > 1).length)

print(tasks.map(task => Held(name: "a", task: task)).length)

print(each(tasks, task =>
{
    var same := task
    return same
}))

print(each(tasks, task =>
{
    spawn safe()
    return task
}))

print([tasks].map(group =>
{
    spawn safe()
    return group[0]
}).length)

print(each(tasks, task => await spawn safe() > 0 ? task : task))
```

Its own, if only what they give comes out.

```chimera each
print(names.map(name => await spawn size(name)))

print(names.map(name =>
{
    var left := spawn size(name)
    var right := spawn safe()
    return await left + await right
}))

print(names.map(name =>
{
    var own := [spawn size(name), spawn safe()]
    return own.length
}))

var log := (name: string) =>
{
    spawn size(name)
}
log("a")

try
{
    print(names.map(name => await spawn risky(name)))
}
catch (error: Fault)
{
    print(error.message)
}

var outer := () =>
{
    var own := spawn safe()
    var inner := (n: int) => n + 1
    return inner(await own)
}
print(outer())
```

## Lambdas in generic functions

Copies of them for a task's type follow the same rule.

```chimera
function relay<T>(items: T[]): int => items.map(item => item).length

function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    print(relay(tasks))
    print(tasks.length)
}
```

```chimera
function relay<T>(items: T[]): int => items.map(item =>
{
    spawn safe()
    return item
}).length

function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    print(relay(tasks))
    print(tasks.length)
}
```

```chimera
function twice<T>(action: () => T): T[] => [action(), action()]

function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    print(twice(() => await spawn safe()))
    print(tasks.length)
}
```

```chimera
function twice<T>(action: () => T): T[] => [action(), action()]

function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    print(twice(() => spawn safe()).length)
    // error CHI0018: a lambda can't return a task that it spawned, because it waits for the task first, so the calls would run one after another
    print(tasks.length)
}
```

```chimera
function all<T>(items: T[], work: (T) => int): int[]
{
    mut var tasks: Task<int>[] = []
    for (item in items)
    {
        tasks.push(spawn work(item))
    }
    return tasks.map(task => await task)
}

function main()
{
    var names := ["a", "bc"]
    mut var tasks: Task<int>[] = []
    for (name in names)
    {
        tasks.push(spawn size(name))
    }
    print(all(names, name => name.length))
    print(tasks.length)
}
```

## Lambdas in tests

They can't either.

```chimera
function main()
{ }

test "starts"
{
    print(await apply(() => spawn safe()))
    // error CHI0018: a lambda can't return a task that it spawned, because it waits for the task first, so the calls would run one after another
}
```
