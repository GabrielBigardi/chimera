# What can hold a task

Structs, tuples and enums can, since they are copied, but not objects, errors or interface values, through which the
task could outlive the function that started it (17.3).

```chimera shared
import std.sync

enum Fault impl Error
{
    Missing
}

interface Waits
{
    wait(): int
    twice(): int => wait() * 2
}

interface Source<T>
{
    get(): T
}

struct Held impl Waits
{
    task: Task<int>
    wait(): int => await task
}

struct Number impl Waits
{
    value: int
    wait(): int => value
}

struct Box<T> impl Source<T>
{
    value: T
    get(): T => value
}

struct Stack<T>
{
    items: T[] = []
    mut push(item: T) { items.push(item) }
    mut pop(): T? => items.pop()
}

enum Job
{
    Idle
    Running(name: string, task: Task<int>)
}

class Node<T>
{
    value: T
    mut next: Node<T>? = null
}

class Phantom<T>
{
    count: int = 0
    sizeOf(value: T): int => 1
}

extension Task<int> impl Waits
{
    wait(): int => await this
}

function risky(): int or Fault => throw Fault.Missing

function safe(): int => 1

function waitFor<T impl Waits>(value: T): int => value.wait()

...
```

## Values

They can hold tasks, and a task's errors come out where it's awaited.

```chimera shared
function main()
{
    ...
}
```

```chimera each
var held := Held(task: spawn risky())
try
{
    print(held.wait() + await held.task)
}
catch (error: Fault)
{
    print(error.message)
}

var box := Box(value: spawn risky())
try
{
    print(await box.get())
}
catch (error: Fault)
{
    print(error.message)
}

mut var stack := Stack<Task<int>>()
stack.push(spawn risky())
var top := stack.pop()
if (top != null)
{
    try
    {
        print(await top)
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}

var job: Job = .Running("a", spawn safe())
switch (job)
{
    .Running(name, task) => print("{name} {await task}")
    .Idle => print(0)
}

var named: (name: string, task: Task<int>)[] = [(name: "a", task: spawn safe())]
for (item in named)
{
    print("{item.name} {await item.task}")
}

var tasks: Map<string, Box<Task<int>?>> = ["a": Box<Task<int>?>(value: spawn safe())]
print(tasks.length)

print(waitFor(Held(task: spawn safe())) + waitFor(spawn safe()))

var phantom := Phantom<Task<int>>()
print(phantom.sizeOf(spawn safe()))

var node := Node(value: 1)
var number: Waits = Number(value: await spawn safe())
print(node.value + number.twice())

var held := Held(task: spawn safe())
var other := held with { task: spawn safe() }
print(held.wait() + other.wait())
```

A task that a field's default spawns is one of the function that makes the value.

```chimera
struct Late
{
    task: Task<int> = spawn risky()
}

function main()
{
    try
    {
        print(await Late().task)
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

```chimera shared
...

function main()
{ }
```

```chimera
struct Late
{
    task: Task<int> = spawn safe()
}

function start(mut late: Late)
{
    late = Late()
    // error CHI0018: a task can't be kept in `late`, which the caller passed, because it would outlive the function that started it
}
```

## They stay in the function

As tasks themselves do.

```chimera shared
...

function main()
{ }
```

```chimera each
function start(): Held => Held(task: spawn safe())
// error CHI0018: a task can't be returned, because it would outlive the function that started it

function start(): Box<Task<int>?> => Box<Task<int>?>(value: spawn safe())
// error CHI0018: a task can't be returned, because it would outlive the…

function start(mut held: Held)
{
    held = Held(task: spawn safe())
    // error CHI0018: a task can't be kept in `held`, which the caller passed, because it would outlive the function that started it
}

function start(mut stack: Stack<Task<int>>) => stack.push(spawn safe())
// error CHI0018: a task can't be kept in `stack`, which the caller passed, because it would outlive the function that started it
```

```chimera
struct Pair
{
    left: Stack<Task<int>>
}

function start(mut pair: Pair)
{
    pair.left.push(spawn safe())
    // error CHI0018: a task can't be kept in `pair`, which the caller passed, because it would outlive the function that started it
}
```

```chimera each
function start(mut held: Held, task: Task<int>)
{
    held = held with { task: task }
}

struct Pool
{
    tasks: Task<int>[] = []
    mut start() { tasks.push(spawn safe()) }
    // error CHI0018: a task can't be kept in `this`, which the caller passed, because it would outlive the function that started it
}

struct Pool
{
    tasks: Task<int>[] = []
    mut add(task: Task<int>) { tasks.push(task) }
}
```

```chimera shared
function main()
{
    ...
}
```

```chimera each
var held := Held(task: spawn safe())
var later := () => held.wait()
// error CHI0018: a lambda can't capture task `held`, because the task could outlive the function that started it
print(later())

var held := Held(task: spawn safe())
print(await spawn waitFor(held)) // error CHI0017: a `Held` can't be sent to another task
```

## Classes

They can't hold a task, whatever is around it.

```chimera shared
...

function main()
{ }
```

```chimera each
class Keeper
{
    task: Task<int> // error CHI0018: a task can't be stored in a class, because it would outlive the function that started it
}

class Keeper
{
    mut task: Task<int>? = null // error CHI0018: a task can't be stored in a class, because it would…
}

class Keeper
{
    mut tasks: Map<string, Task<int>[]> = [:] // error CHI0018: a task can't be stored in a class, because it would…
}

shared class Keeper
{
    mut held: Held? = null // error CHI0018: a task can't be stored in a class, because it would…
}

class Keeper
{
    job: (int, Job) // error CHI0018: a task can't be stored in a class, because it would outlive the function that started it
}

class Keeper<T>
{
    task: Task<T> // error CHI0018: a task can't be stored in a class, because it would outlive the function that started it
}

class Keeper
{
    box: Box<Task<int>> // error CHI0018: a task can't be stored in a class, because it would…
}

class Bad impl Error
{
    task: Task<int> // error CHI0018: a task can't be stored in a class, because it would outlive the function that started it
}
```

Only the class itself is wrong, not what uses it.

```chimera
class Keeper
{
    task: Task<int> // error CHI0018: a task can't be stored in a class, because it would outlive the function that started it
}

class Outer
{
    keeper: Keeper
}

function start(): Keeper => Keeper(task: spawn safe())

function main()
{
    print(await start().task)
}
```

Nor can a class that's given a task's type.

```chimera each
function use(node: Node<Task<int>>)
// error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a class, because it would outlive the function that started it
{ }

struct Keeper
{
    nodes: Node<Task<int>>[] // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
}

class Keeper
{
    node: Node<Task<int>>? // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
}
```

```chimera shared
function main()
{
    ...
}
```

```chimera each
var node: Node<Task<int>>? = null // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
print(node == null)

var node := Node<Task<int>>(value: spawn safe()) // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
print(await node.value)

var node := Node(value: spawn safe()) // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
print(await node.value)

var node := Box(value: Node(value: spawn safe())) // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
print(await node.value.value)

var node := Node(value: Held(task: spawn safe()))
// error CHI0018: a task can't be stored in `Node<Held>`, which is a class, because it would outlive the function that started it
print(node.value.wait())
```

```chimera shared
...

function main()
{ }
```

```chimera each
function wrap<T>(task: Task<T>) => print(Node(value: task).next == null)
// error CHI0018: a task can't be stored in `Node<Task<T>>`, which is a class, because it would outlive the function that started it
```

```chimera
function wrap<T>(value: T): Node<T> => Node(value: value)

function main()
{
    print(await wrap(spawn safe()).value) // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a…
}
```

```chimera shared
function main()
{
    ...
}
```

```chimera each
var channel := sync.Channel<Task<int>>()
// error CHI0018: a task can't be stored in `ChannelState<Task<int>>`, which is a class, because it would outlive the function that started it
channel.send(spawn safe())
```

## Errors

An error is thrown out of the function.

```chimera shared
...

function main()
{ }
```

```chimera each
enum Bad impl Error
{
    Running(task: Task<int>)
    // error CHI0018: a task can't be stored in an error, because it would outlive the function that started it
}

struct Bad impl Error
{
    held: Held // error CHI0018: a task can't be stored in an error, because it would outlive the function that started it
}
```

```chimera
enum Bad<T> impl Error
{
    Running(value: T)
}

function main()
{
    var bad := Bad.Running(spawn safe())
    // error CHI0018: a task can't be stored in `Bad<Task<int>>`, which is an error, because it would outlive the function that started it
    print(bad.message)
}
```

```chimera
enum Bad<T> impl Error
{
    Running(value: T)
}

function start(): int or Bad<Task<int>> => 1 // error CHI0018: a task can't be stored in `Bad<Task<int>>`, which is an…
```

## Interface values

An interface value says nothing of the task that's in it.

```chimera shared
...

function main()
{ }
```

```chimera each
function start(): Waits => Held(task: spawn safe())
// error CHI0018: a `Held` can hold a task, so it can't be used as a `Waits`, which could outlive the function that started the task

function start(): Waits? => Held(task: spawn safe()) // error CHI0018: a `Held` can hold a task, so it can't be used as a…

function start(mut all: Waits[])
{
    all.push(Held(task: spawn safe())) // error CHI0018: a `Held` can hold a task, so it can't be used as a…
}

function start(waits: Waits = Held(task: spawn safe())) // error CHI0018: a `Held` can hold a task, so it can't be used as a…
{ }
```

```chimera shared
function main()
{
    ...
}
```

```chimera each
var held: Held? = Held(task: spawn safe())
var waits: Waits? = held
// error CHI0018: a `Held?` can hold a task, so it can't be used as a `Waits`, which could outlive the function that started the task
print(waits == null)
```

```chimera shared
...

function main()
{ }
```

```chimera each
function start(): Waits => spawn safe()
// error CHI0018: a `Task<int>` is a task, so it can't be used as a `Waits`, which could outlive the function that started the task

function start(): Source<Task<int>> => Box(value: spawn safe())
// error CHI0018: a `Box<Task<int>>` can hold a task, so it can't be used as a `Source<Task<int>>`, which could outlive the function that started the task
```

A member that the interface has a default for is called through an interface value (13.3). What the `catch` is for
can't be known, but that isn't the mistake.

```chimera shared
function main()
{
    ...
}
```

```chimera each
var held := Held(task: spawn risky())
try
{
    print(held.twice()) // error CHI0018: a `Held` can hold a task, so it can't be used as a…
}
catch (error: Fault)
{
    print(error.message)
}
```

```chimera
function use(waits: Waits): int => waits.wait()

function main()
{
    var held := Held(task: spawn risky())
    try
    {
        print(use(held)) // error CHI0018: a `Held` can hold a task, so it can't be used as a…
    }
    catch (error: Fault)
    {
        print(error.message)
    }
}
```

## Generic functions

Only the copy of a generic function for a task's type shows that there's one.

```chimera
function same<T>(value: T): T => value

function main()
{
    print(await same(spawn safe()))
}
```

```chimera
function count<T>(value: T): int
{
    var node := Node(value: value)
    return node.next == null ? 1 : 2
}

function main()
{
    print(count(1))
}
```

```chimera
function count<T>(value: T): int
{
    var node := Node(value: value)
    // error CHI0018: a task can't be stored in `Node<Task<int>>`, which is a class, because it would outlive the function that started it
    return node.next == null ? 1 : 2
}

function main()
{
    print(count(spawn safe()))
}
```

```chimera
function first<T>(value: T): int => second(Box(value: value))

function second<T>(value: T): int => Node(value: value).next == null ? 1 : 2
// error CHI0018: a task can't be stored in `Node<Box<Task<int>>>`, which is a class, because it would outlive the function that started it

function main()
{
    print(first(spawn safe()))
}
```

```chimera
function later<T>(value: T): () => T => () => value

function main()
{
    print(later(1)())
}
```

```chimera
function later<T>(value: T): () => T => () => value
// error CHI0018: a lambda can't capture task `value`, because the task could outlive the function that started it

function main()
{
    print(await later(spawn safe())())
}
```

```chimera
function hide<T>(box: Box<T>): Source<T> => box

function main()
{
    print(hide(Box(value: 1)).get())
}
```

```chimera
function hide<T>(box: Box<T>): Source<T> => box
// error CHI0018: a `Box<Task<int>>` can hold a task, so it can't be used as a `Source<Task<int>>`, which could outlive the function that started the task

function main()
{
    print(await hide(Box(value: spawn safe())).get())
}
```

```chimera
function twice<T impl Waits>(value: T): int => value.twice()

function main()
{
    print(twice(Number(value: 1)))
}
```

```chimera
function twice<T impl Waits>(value: T): int => value.twice()
// error CHI0018: a `Held` can hold a task, so it can't be used as a `Waits`, which could outlive the function that started the task

function main()
{
    print(twice(Held(task: spawn safe())))
}
```
