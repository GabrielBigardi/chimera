# Null checks

A check that a value is not `null` holds for as long as nothing may have changed it (6.7, 7.12).

## What ends a check

A change that can run before the use does, wherever it is written.

```chimera shared
class Node
{
    value: int
}

struct Holder
{
    node: Node?
    count: int = 0

    mut clear() { node = null }
    mut cleared(): bool
    {
        node = null
        return true
    }
}

struct Point
{
    x: int
    y: int

    mut move() { x += 1 }
    mut moved(): bool
    {
        x += 1
        return true
    }
}

enum Fault impl Error
{
    Missing
}

function risky(): int or Fault => throw Fault.Missing

function find(): Node? => null

function wipe(mut holder: Holder)
{
    holder.clear()
}

function drop(mut node: Node?): bool
{
    node = null
    return true
}

function main()
{
    mut var node: Node? = Node(value: 1)
    mut var holder := Holder(node: Node(value: 1))
    if (node == null)
    {
        return
    }
    drop(mut holder.node)
    wipe(mut holder)
    ...
}
```

```chimera each
try
{
    node = null
    print(risky())
}
catch
{
    print(node.value) // error CHI0014: `node` might be `null`
}

try
{
    print(risky())
}
catch
{
    node = null
}
finally
{
    print(node.value) // error CHI0014: `node` might be `null`
}

defer print(node.value) // error CHI0014: `node` might be `null`
node = null

for (_ in 0..<2)
{
    print(node.value) // error CHI0014: `node` might be `null`
    node = null
}

if (holder.node == null)
{
    return
}
holder.clear()
print(holder.node.value) // error CHI0014: `node` might be `null`

if (holder.node == null)
{
    return
}
wipe(mut holder)
print(holder.node.value) // error CHI0014: `node` might be `null`

if (holder.node == null)
{
    return
}
holder.node = null
print(holder.node.value) // error CHI0014: `node` might be `null`

if (holder.node == null)
{
    return
}
holder = Holder(node: null)
print(holder.node.value) // error CHI0014: `node` might be `null`

if (node != null && [drop(mut node)].length > 0)
{
    print(node.value) // error CHI0014: `node` might be `null`
}

if (node != null && "{drop(mut node)}" != "")
{
    print(node.value) // error CHI0014: `node` might be `null`
}

if (holder.node != null && holder.cleared())
{
    print(holder.node.value) // error CHI0014: `node` might be `null`
}

var other := find()
do
{
    print(other.value) // error CHI0014: `other` might be `null`
}
while (other != null)
```

```chimera
function clear(mut value: string?): bool
{
    value = null
    return true
}

function main()
{
    mut var value: string? = "text"
    if (value != null && clear(mut value))
    {
        print(value.length) // error CHI0014: `value` might be `null`
    }
}
```

## What doesn't

Changing part of a value leaves the rest as it was.

```chimera shared
class Node
{
    value: int
}

struct Holder
{
    node: Node?
    count: int = 0

    mut clear() { node = null }
    mut cleared(): bool
    {
        node = null
        return true
    }
}

struct Point
{
    x: int
    y: int

    mut move() { x += 1 }
    mut moved(): bool
    {
        x += 1
        return true
    }
}

enum Fault impl Error
{
    Missing
}

function risky(): int or Fault => throw Fault.Missing

function find(): Node? => null

function wipe(mut holder: Holder)
{
    holder.clear()
}

function drop(mut node: Node?): bool
{
    node = null
    return true
}

function main()
{
    mut var node: Node? = Node(value: 1)
    mut var holder := Holder(node: Node(value: 1))
    if (node == null)
    {
        return
    }
    drop(mut holder.node)
    wipe(mut holder)
    ...
}
```

```chimera each
mut var point: Point? = Point(x: 1, y: 2)
if (point == null)
{
    return
}
point.x = 3
point.move()
print(point.x)

mut var pair := (a: find(), b: find())
if (pair.a == null)
{
    return
}
pair.b = null
print(pair.a.value)

if (holder.node == null)
{
    return
}
holder.count = 3
print(holder.node.value)

try
{
    print(risky())
}
catch
{
    print(node.value)
}
finally
{
    print(node.value)
}

mut var items: int[]? = [1]
if (items == null)
{
    return
}
items.push(2)
items[0] = 3
print(items.length)

mut var point: Point? = Point(x: 1, y: 2)
if (point != null && point.moved())
{
    print(point.x)
}
```

## Variables that others can change

A `mut` argument may be changed by the call, and a variable by whoever has its address, wherever in the code before
that happens.

```chimera shared
function change(mut value: string?): bool
{
    value = null
    return true
}

function reach(value: string?*): bool
{
    unsafe
    {
        *value = null
    }
    return true
}

function main()
{
    var flag := "a".length == 1
    mut var x: string? = "x"
    var fixed: string? = "y"
    var later: string? = flag ? null : "z"
    var pointer: int*? = null
    unsafe
    {
        if (x != null && fixed != null)
        {
            ...
        }
        print(pointer == null)
    }
}
```

```chimera each
change(mut x)
print(x.length) // error CHI0014: `x` might be `null`

reach(&x)
print(x.length) // error CHI0014: `x` might be `null`

var done := flag && change(mut x)
print(x.length) // error CHI0014: `x` might be `null`

var done := flag || reach(&x)
print(x.length) // error CHI0014: `x` might be `null`

var done := flag ? change(mut x) : false
print(x.length) // error CHI0014: `x` might be `null`

var done := flag ? false : reach(&x)
print(x.length) // error CHI0014: `x` might be `null`

if (reach(&x) && x.length > 0) // error CHI0014: `x` might be `null`
{
    print(1)
}

switch (1)
{
    1 =>
    {
        if (later == null)
        {
            return
        }
        print(later.length)
    }
    _ => print(later.length) // error CHI0014: `later` might be `null`
}

switch (1)
{
    1 =>
    {
        if (later == null)
        {
            return
        }
    }
    _ => { }
}
print(later.length) // error CHI0014: `later` might be `null`

switch (1)
{
    1 => change(mut x)
    _ => { }
}
print(x.length) // error CHI0014: `x` might be `null`

switch (1)
{
    1 when change(mut x) => print(1)
    _ => print(x.length) // error CHI0014: `x` might be `null`
}

switch (1)
{
    1 =>
    {
        if (later == null)
        {
            return
        }
    }
    _ => return
}
print(later.length)

var length := switch (1) // warning CHI0302: variable `length` isn't used
{
    1 => x.length
    _ => fixed.length
}
print(x.length)

*pointer = 1 // error CHI0014: `pointer` might be `null`

print(*pointer) // error CHI0014: `pointer` might be `null`

var done := flag && x.length > 1 ? x.length : 2 // warning CHI0302: variable `done` isn't used
print(x.length)

var address := &fixed // warning CHI0302: variable `address` isn't used
print(fixed.length)
```

## A check doesn't make a variable changeable

It says that a variable is not `null`, not that it can change.

```chimera shared
struct Counter
{
    count: int
    mut step() { count += 1 }
}

struct Holder
{
    inner: Counter?
}

function main()
{
    ...
}
```

```chimera each
var fixed: Counter? = Counter(count: 1)
if (fixed != null)
{
    fixed.step() // error CHI0003: `fixed` can't be changed because it was declared with `var`
}

mut var free: Counter? = Counter(count: 1)
if (free != null)
{
    free.step()
    print(free.count)
}

var holder := Holder(inner: Counter(count: 1))
if (holder.inner != null)
{
    holder.inner.step() // error CHI0003: `holder` can't be changed because it was declared with `var`
}
```
