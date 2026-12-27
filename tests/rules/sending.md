# What can be sent to a task

A task can only be sent what it can use: values and shared objects, but not plain ones, which two tasks could change
at once (17.4). What functions and interface values have in them shows where they're made, so they're followed to
there.

```chimera shared
interface Waits
{
    wait(): int
    twice(): int => wait() * 2
    start(): int => await spawn wait()
}

interface Runner
{
    run(action: () => int): int
}

class Node impl Waits
{
    mut value: int = 1
    wait(): int => value
}

shared class Safe impl Waits
{
    mut value: int = 1
    mut action: (() => int)? = null
    wait(): int => value
}

struct Plain impl Waits
{
    value: int = 1
    wait(): int => value
}

struct Button
{
    action: () => int
    press(): int => await spawn call(action)
    mut change(next: () => int) { action = next }
}

struct Now impl Runner
{
    run(action: () => int): int => action()
}

struct Later impl Runner
{
    run(action: () => int): int => await spawn action()
}

class Held
{
    action: () => int
}

enum Work
{
    None
    Some(action: () => int)
}

mut var last: (() => int)? = null
mut var all: Waits[] = []

function look(waits: Waits): int => waits.wait()

function call(action: () => int): int => action()

function sent(action: () => int): int => await spawn call(action)

function sentOn(name: string, work: () => int): int => sent(work)

function kept(action: () => int)
{
    last = action
}

function given(action: () => int = () => 1): int => await spawn call(action)

function same<T>(value: T): T => value

function counting(node: Node): () => int => () => node.value

function counter(): () => int
{
    var node := Node()
    return () => node.value
}

function logged(action: () => int): () => int => () => action() + 1

function fill(mut list: (() => int)[], action: () => int) => list.push(action)

function again(action: () => int, times: int): () => int => times == 0 ? action : again(() => action(), times - 1)

function through(runner: Runner, action: () => int): int => runner.run(action)

...
```

## Functions and interface values

Written at the call, or in a variable first.

```chimera shared
function main()
{
    var node := Node()
    var safe := Safe()
    ...
    print(node.value + safe.value)
}
```

```chimera each
spawn call(() => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

spawn look(node) // error CHI0017: a `Node` can't be sent to another task

spawn node.twice() // error CHI0017: a `Node` can't be sent to another task

spawn node.start() // error CHI0017: a `Node` can't be sent to another task

var action := () => node.value // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn action()

var waits: Waits = node // error CHI0017: a `Node` can't be sent to another task
spawn look(waits)

var waits: Waits? = node // error CHI0017: a `Node` can't be sent to another task
if (waits != null)
{
    spawn look(waits)
}

function inner(): int => node.value
spawn inner() // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

function inner(): int => node.value
spawn call(inner) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

function inner(): int => node.value
spawn call(() => inner()) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

var action := () => node.value // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn call(() => action() + 1)

var nodes := [node]
spawn call(() => nodes.length) // error CHI0017: this function uses `nodes`, a `Node[]`, so it can't be sent to another task

mut var action := () => 1
action = () => node.value // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn call(action)

mut var waits: Waits? = null
waits ??= node // error CHI0017: a `Node` can't be sent to another task
if (waits != null)
{
    spawn look(waits)
}

spawn call(safe.value > 1 ? () => 1 : () => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…

spawn call(switch (safe.value) { 1 => () => 1
    _ => () => node.value }) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

var none: (() => int)? = null
spawn call(none ?? (() => node.value)) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
```

Inside other values.

```chimera each
var button := Button(() => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn call(button.action)

mut var button := Button(() => 1)
button.action = () => node.value // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn call(button.action)

var button := Button(() => 1) with { action: () => node.value }
// error CHI0017: this function uses `node`, a `Node`, so it can't be…
spawn call(button.action)

var pair := (one: 1, action: () => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
spawn call(pair.action)

var (one, action) := (1, () => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
spawn call(action)

mut var list: Waits[] = []
list.push(node) // error CHI0017: a `Node` can't be sent to another task
spawn look(list[0])

var list: Waits[] = [Plain(), node] // error CHI0017: a `Node` can't be sent to another task
for (item in list)
{
    spawn look(item)
}

var list: Waits[] = [Plain(), node] // error CHI0017: a `Node` can't be sent to another task
spawn look(list.filter(item => item.wait() > 1)[0])

var map: Map<string, () => int> = ["a": () => node.value] // error CHI0017: this function uses `node`, a `Node`, so it can't be…
var action := map["a"]
if (action != null)
{
    spawn action()
}

var work: Work = .Some(() => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
switch (work)
{
    .Some(action) =>
    {
        spawn action()
    }
    .None => { }
}

var work: Work = .Some(() => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
if (work is .Some(action))
{
    spawn action()
}

var actions := [1, 2].map(n => () => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
spawn call(actions[0])

[() => node.value].map(action => await spawn action()) // error CHI0017: this function uses `node`, a `Node`, so it can't be…

var action := [() => 1, () => node.value].reduce(() => 0, (first, second) => second)
// error CHI0017: this function uses `node`, a `Node`, so it can't be…
spawn call(action)
```

## Functions that send what they're given

What's wrong is in the call that gives it to them.

```chimera shared
function main()
{
    var node := Node()
    var safe := Safe()
    ...
    print(node.value + safe.value)
}
```

```chimera each
sent(() => node.value)
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `sent` does with `action`

sentOn("a", () => node.value)
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `sentOn` does with `work`

given(() => node.value)
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `given` does with `action`

Button(() => node.value).press()
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `Button.press` does

same(sent)(() => 1)
// error CHI0017: `sent` can't be used as a function value, because whoever calls it can't know that what it's given is sent to another task

function local(work: () => int): int => await spawn work()
local(() => node.value)
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `local` does with `work`

through(Later(), () => node.value)
// error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task, which `through` does with `action`

var waits: Waits = node // error CHI0017: a `Node` can't be sent to another task, which `Waits.start` does
waits.start()
```

Functions that give back, or put somewhere, what they're given or made themselves.

```chimera each
spawn call(same(() => node.value)) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

spawn call(logged(logged(() => node.value))) // error CHI0017: this function uses `node`, a `Node`, so it can't be…

spawn call(counting(node)) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

spawn call(counter()) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

spawn call(again(() => node.value, 3)) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task

mut var list: (() => int)[] = []
fill(mut list, () => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be sent to another task
spawn list[0]()

mut var button := Button(() => 1)
button.change(() => node.value) // error CHI0017: this function uses `node`, a `Node`, so it can't be…
button.press()
```

Where it was made can't be seen.

```chimera each
var held := Held(() => 1)
spawn call(held.action) // error CHI0017: what this function uses isn't known here, so it can't be sent to another task

var action := safe.action // error CHI0017: what this function uses isn't known here, so it can't be sent to another task
if (action != null)
{
    spawn action()
}

var made := await spawn counter() // error CHI0017: what this function uses isn't known here, so it can't be sent to another task
spawn call(made)

var run := (action: () => int) => await spawn action() // error CHI0017: what this function uses isn't known here, so it can't…
run(() => 1)
```

## Top-level variables

Every task can use them.

```chimera shared
function main()
{
    var node := Node()
    var safe := Safe()
    ...
    print(node.value + safe.value)
}
```

```chimera each
last = () => node.value
// error CHI0035: this function uses `node`, a `Node`, so it can't be kept in a top-level `mut var`, where other tasks could use it

last ??= () => node.value // error CHI0035: this function uses `node`, a `Node`, so it can't be…

all.push(node) // error CHI0035: a `Node` can't be kept in a top-level `mut var`, where other tasks could use it

all = [Plain(), node] // error CHI0035: a `Node` can't be kept in a top-level `mut var`, where other tasks could use it

kept(() => node.value)
// error CHI0035: this function uses `node`, a `Node`, so it can't be kept in a top-level `mut var`, where other tasks could use it, which `kept` does with `action`
```

## What can be sent

What only has values and shared objects in it, however it gets there.

```chimera shared
function main()
{
    var node := Node()
    var safe := Safe()
    ...
    print(node.value + safe.value)
}
```

```chimera each
var n := 1
spawn call(() => n)
spawn call(() => safe.value + safe.wait())
spawn look(safe)
spawn look(Plain())
spawn safe.twice()
spawn Plain().start()

function inner(): int => safe.value
spawn inner()
spawn call(inner)
function plain(): int => 1
spawn call(plain)

var list: Waits[] = [Plain(), safe]
for (item in list)
{
    spawn look(item)
}
var found := list.find(item => item.wait() > node.value)
if (found != null)
{
    spawn look(found)
}

sent(() => safe.value)
sentOn("a", () => 1)
given()
Button(() => safe.value).press()
through(Later(), () => safe.value)
spawn call(same(() => 1))
spawn call(logged(() => safe.value))
spawn call(again(() => 1, 3))

mut var list: (() => int)[] = []
fill(mut list, () => 1)
spawn list[0]()
last = () => 1
last = null
all.push(Plain())
all = [safe]
kept(() => safe.value)
if (last != null)
{ }
for (waits in all)
{
    spawn look(waits)
}

var actions := [1, 2].map(n => () => n)
spawn call(actions[0])
actions.map(action => await spawn action())
```

Nor does it matter what's never sent.

```chimera each
print(call(() => node.value) + look(node) + node.twice() + call(Button(() => node.value).action) + call(Held(() => node.value).action))
print([1].map(n => n + node.value))
spawn call(() => 1)

print(call(same(() => node.value)))
spawn call(same(() => 1))
print(call(logged(() => node.value)))
spawn call(logged(() => 1))

var held := node.value
spawn call(() => held)
var numbers := [node].map(item => item.value)
spawn call(() => numbers.length)

safe.action = () => node.value
```

## Handlers

The library gives a handler to a task for each connection.

```chimera whole
import std.http
import std.net

class Visits
{
    mut count: int = 0
}

function serveAll(server: http.Server, handler: (http.Request) => http.Response) =>
    server.serve(handler)

function main()
{
    var visits := Visits()
    serveAll(http.listen("", 8080), request => http.text("{visits.count}"))
    // error CHI0017: this function uses `visits`, a `Visits`, so it can't be sent to another task, which `serveAll` does with `handler`
    http.listen("", 8081).serve(request => http.text("{visits.count}"))
    // error CHI0017: this function uses `visits`, a `Visits`, so it can't be sent to another task, which `Server.serve` does with `handler`
}
```

```chimera whole
import std.http
import std.net // warning CHI0301: import `std.net` isn't used

shared class Visits
{
    mut count: int = 0
}

function serveAll(server: http.Server, handler: (http.Request) => http.Response) =>
    server.serve(handler)

function main()
{
    var visits := Visits()
    serveAll(http.listen("", 8080), request => http.text("{visits.count}")) // warning CHI0302: variable `request` isn't used
    http.listen("", 8081).serve(request => http.text("{visits.count}")) // warning CHI0302: variable `request` isn't used
}
```
