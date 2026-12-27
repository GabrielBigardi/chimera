# Programs without mistakes

Some look as if they had one. `chi` has nothing to say about them.

## Right

```chimera in main
print(capture(() =>
{
    mut var x := 1
    x = risky(1)
    return 1
}))

print(capture(() =>
{
    names[risky(1)] = "a"
    return 1
}))

print(capture(() =>
{
    if (risky(1) > 1)
    { }
    return 1
}))

print(capture(() =>
{
    if (limit > 1)
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    if (limit > 1)
    { }
    else
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    while (risky(1) > 1)
    { }
    return 1
}))

print(capture(() =>
{
    while (limit > 99)
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    try
    { }
    finally
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    try
    {
        print(1)
    }
    catch
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    switch (risky(1))
    {
        _ => { }
    }
    return 1
}))

print(capture(() =>
{
    switch (limit)
    {
        n when risky(n) > 1 => { }
        _ => { }
    }
    return 1
}))

print(capture(() =>
{
    switch (limit)
    {
        _ => risky3()
    }
    return 1
}))

print(capture(() =>
{
    lock (total)
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    return add(risky(1))
    return 1
}))

print(capture(() =>
{
    return [1, 2][risky(1)]
    return 1
}))

print(capture(() =>
{
    return "{risky(1)}".length
    return 1
}))

print(capture(() =>
{
    return Box(value: risky(1)).value
    return 1
}))

print(capture(() =>
{
    return switch (limit)
    {
        n when risky(n) > 1 => 1
        _ => 2
    }
    return 1
}))

print(capture(() =>
{
    return switch (limit)
    {
        1 => risky(1)
        _ => 2
    }
    return 1
}))

print(capture(() =>
{
    return switch (risky(1))
    {
        _ => 2
    }
    return 1
}))

print(capture(() =>
{
    return (risky(1) as u8) as int
    return 1
}))

print(capture(() =>
{
    return Node(value: risky(1)).value
    return 1
}))

print(capture(() =>
{
    return maybeLimit?.max(risky(1)) ?? 1
    return 1
}))

print(capture(() =>
{
    return byKey["a"] ?? risky(1)
    return 1
}))

print(capture(() =>
{
    if (risky(1) is 3)
    { }
    return 1
}))

print(capture(() =>
{
    return await spawn risky(1)
    return 1
}))

print(capture(() =>
{
    risky3()
    return unknown(1)
    return 1
}))

print(capture(() =>
{
    return -risky(1)
    return 1
}))

print(capture(() =>
{
    total = risky(1)
    return 1
}))

var a: int? = 1
if (a == null || limit > 1)
{
    return
}
print(a + 1)

names.clear()
limit.toString()

print(null == 3)
print(null == find())
print(maybeLimit == null)
print(Node(value: 1) == null)

unsafe
{
    mut var n := 1
    var p := &n
    p[0] = 2
}

defer
{
    var f := () =>
    {
        return
    }
    f()
}

mut var l: int[]? = [1]
if (l != null && l.pop() != null)
{
    print(l.length)
}

print(Dial().hidden())

print(origin.secret())

print(Point.hidden)

var n := Node(value: 1)
var f := () => n.value // error CHI0017: this function uses `n`, a `Node`, so it can't be sent to another task
spawn f()

print(((((((((1 + 2)))))))))

print(null == null)

print(null)

print(1 == null)

unsafe
{
    print(callBack(n => n + 1, 2))
    mut var data: u8[] = [1, 2]
    fill(data.pointer, 2)
    var native := Native(a: 1, b: 2)
    print(native.b)
}

assert(limit > 3, "message")
assert(message: "m", condition: true)
assertEqual(1.5, 1)
assertEqual(expected: [1], actual: [2])
assertThrows(Fault.Missing, () => risky(9))
print(capture(() => risky(3)))
print(capture(() => unknown(3)))
print(sizeOf(Point) + alignOf(int[4]) + sizeOf(Native))

print(3.squared())
print(env.programPath.length)

for (i in Dial(turns: 1))
{
    print(i)
}
for (i in Dial())
{
    print(i)
}
for (i in Countdown(left: 1))
{
    print(i)
}

while (true)
{
    if (limit > 1)
    {
        print(1)
    }
    else if (limit > 2)
    {
        break
    }
    try
    {
        print(1)
    }
    finally
    { }
    switch (limit)
    {
        1 => print(1)
        _ => { }
    }
}
```

```chimera each
class Default3
{
    a: int = limit
    b: int[] = [limit]
    mut c: int
    d: int? = null
    constructor(limit: string) { c = limit.length }
}

function use(f: () => int or Fault, g: () => int)
{
    print(capture(() => f()))
    print(capture(() => g()))
    print(capture(f))
}
```

```chimera
struct Deep
{
    a: Inner = Inner()
    b: Inner?
    c: Map<string, Inner>
}

struct Inner
{
    x: int = limit + 1
    y: string = "{limit}"
    z: (int, string) = (1, "a")
    w: Shape = .Empty
}

function use(): Deep => Deep.fromJson("")
```

```chimera
class Loop3
{
    mut next: Loop3?
    value: int
}

function walk(start: Loop3?): int
{
    mut var current := start
    mut var sum := 0
    while (current != null)
    {
        sum += current.value
        current = current.next
    }
    return sum
}
```

```chimera each
function loop(): int
{
    while (true)
    {
        continue
    }
}

function end(): int
{
    if (limit > 1)
    {
        return 1
    }
    else
    {
        return 2
    }
}

function end(): int
{
    try
    {
        return 1
    }
    finally
    { }
}

function end(): int
{
    try
    { }
    finally
    {
        return 1
    }
}

function end(): int
{
    try
    {
        throw Fault.Missing
    }
    catch
    {
        return 1
    }
}

function end(): int
{
    lock (total)
    {
        return 1
    }
}

function end(): int
{
    unsafe
    {
        return 1
    }
}

function end(): int
{
    do
    {
        return 1
    }
    while (true)
}

function end(): int
{
    while (true)
    {
        return 1
    }
}

function end(): int
{
    defer print(1)
    return 1
}

function end(): int
{
    switch (limit)
    {
        1 => throw Fault.Missing
        _ => panic("")
    }
}

function end(): int
{
    stop()
}

function end(): int
{
    return stop()
}

function use(a: int)
{
    if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
    else if (a == 1)
    { }
}

@export("x")
var a := 3

function endless(): int
{
    while (true)
    { }
}

function never3(): never
{
    throw Fault.Missing
}

function thrown2(n: int): int or Fault => n > 1 ? throw .Missing : 1

function allPaths(n: int): int
{
    switch (n)
    {
        1 => return 1
        _ => return 2
    }
}

function guarded(): int
{
    try
    {
        return 1
    }
    catch
    {
        return 2
    }
}
```

```chimera
extension int
{
    plus(n: int): int => this + n + abs()
}

function use(): int => 3.plus(4)
```

```chimera each
extension int[]
{
    last2: int => this[length - 1] + sum()
}
```

```chimera
interface Shown
{
    show(): string => "{this}"
    other(): int => show().length
}

struct S impl Shown
{
    a: int
}

function use(): int => S(a: 1).other()
```

```chimera each
enum Coded: int
{
    A = 6 / 2 * 2
    B = -4 >> 1
    C = 0xF0 ^ 0xFF
}
```

```chimera
struct Json
{
    a: int = 3
    b: string[] = ["x"].map(t => t + "y")
    c: int = add(1)
}

function use(): Json => Json.fromJson("")

function use2(): Json => Json.fromJson("")
```

```chimera
mut var state3 := State3()

struct State3
{
    deep: Deep3 = Deep3()
    pair: (list: int[], n: int) = (list: [1], n: 2)
    mut touch() { change(mut deep.items[0]) }
    mut pass() { touchAll(mut deep) }
}

struct Deep3
{
    items: Point[] = [Point(x: 1)]
    more: Point[] = []
    mut own() { change(mut items[0]) }
}

function change(mut p: Point)
{
    state3.deep.items.push(p)
    p.x = 1
}

function touchAll(mut d: Deep3)
{
    change(mut d.items[0])
}

function use()
{
    change(mut state3.deep.more[0])
}

function main()
{ }
```

```chimera
mut var state3 := State3()

struct State3
{
    deep: Deep3 = Deep3()
    pair: (list: int[], n: int) = (list: [1], n: 2)
    mut touch() { change(mut deep.items[0]) }
    mut pass() { touchAll(mut deep) }
}

struct Deep3
{
    items: Point[] = [Point(x: 1)]
    more: Point[] = []
    mut own() { change(mut items[0]) }
}

function change(mut p: Point)
{
    state3.deep.items.push(p)
    p.x = 1
}

function touchAll(mut d: Deep3)
{
    change(mut d.items[0])
}

function use()
{
    mut var local := Deep3()
    touchAll(mut local)
    local.own()
    change(mut local.items[0])
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        try
        {
            print(1)
        }
        finally
        {
            risky3()
        }
    }
    catch (e: Fault)
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    var e: Error = Fault.Missing
    try
    {
        throw e
    }
    catch (s: Snag)
    {
        print(s.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print(1)
    }
    catch
    {
        print(2)
    }
}

function main()
{ }
```

```chimera
function use()
{
    var task := spawn risky(1)
    try
    {
        print(await task)
    }
    catch (e: Fault)
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        unknown(9)
    }
    catch (e: Fault)
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print([1].map(n => risky(n)))
    }
    catch (e: Fault)
    {
        print(e.message)
    }
}

function main()
{ }
```

```chimera
function use()
{
    switch (limit)
    {
        n when risky(n) > 1 => risky3()
        _ => throw Snag.Bad
    }
}

function main()
{ }
```

```chimera
function use()
{
    while (risky(1) > 1)
    {
        risky3()
    }
    for (i in [risky(1)])
    {
        print(i)
    }
    lock (total)
    {
        risky3()
    }
    var (a, b) := (risky(1), 2)
    print(a + b)
    total = risky(1)
}

function main()
{ }
```

```chimera
function use()
{
    defer
    {
        try
        {
            risky3()
        }
        catch
        { }
    }
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    call(() => risky(1))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    maybe(() => risky(1))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    function local(): int => risky(1)
    print(local())
    print(call(local))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    print([1].map(n => risky(n)))
    print([2, 1].sortBy(n => risky(n)))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    print([1].reduce(0, (a, n) => a + risky(n)))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    print(apply(3, n => risky(n)))
    print(later(() => risky(1), n => risky(n)))
}

function main()
{ }
```

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    assertThrows(Fault.Missing, () => risky(1))
    print(capture(() => risky(1)))
}

function main()
{ }
```

```chimera
function a(): void or Fault
{
    risky3()
}

function main()
{ }
```

```chimera
function a(): void or Snag or Fault
{
    risky3()
}

function main()
{ }
```

```chimera
function a(): void or Error
{
    risky3()
}

function main()
{ }
```

```chimera
function a(f: () => int): int or Snag => f()

function b(): int => a(() => risky(1))

function main()
{ }
```

```chimera
@export("a")
function a()
{
    try
    {
        risky3()
    }
    catch
    { }
}

function main()
{ }
```

```chimera
class Closing
{
    value: int
    destructor() { print(value) }
}

function main()
{ }
```

```chimera
interface Runner
{
    run(): int or Fault
}

struct Fast impl Runner
{
    run(): int => risky(1)
}

function main()
{ }
```

```chimera
interface Runner
{
    run(): int or Error
}

struct Fast impl Runner
{
    run(): int => risky(1)
}

function main()
{ }
```

```chimera
interface Runner
{
    run(): int
    ready: bool => risky(1) > 1
}

struct Fast impl Runner
{
    run(): int => 1
}

function main()
{ }
```

```chimera
mut var state := State()

struct State
{
    items: Point[] = [Point(x: 1)]
    other: Point[] = []
    index: Map<string, int> = [:]
    maybe: int[]? = null
}

function change(mut p: Point)
{
    state.other.push(p)
    p.x = 1
}

function use()
{
    change(mut state.items[0])
}

function main()
{ }
```

```chimera
mut var state := State()

struct State
{
    items: Point[] = [Point(x: 1)]
    other: Point[] = []
    index: Map<string, int> = [:]
    maybe: int[]? = null
}

function change(mut p: Point, n: int = 1)
{
    p.x = state.items.length + n
}

function use()
{
    change(mut state.items[0])
}

function main()
{ }
```

```chimera
mut var state := State()

struct State
{
    items: Point[] = [Point(x: 1)]
    other: Point[] = []
    index: Map<string, int> = [:]
    maybe: int[]? = null
}

function change(mut n: int)
{
    state.maybe?.push(1)
    n = 1
}

function use()
{
    if (limit > 1)
    {
        change(mut names2[0])
    }
}

mut var names2 := [1]

function main()
{ }
```

```chimera
function use()
{
    var task := spawn work(1)
    var f := (t: Task<int>) => await t
    print(f(task))
}

function main()
{ }
```

```chimera
function use()
{
    print(await spawn work(1))
    total = 1
}

function main()
{ }
```

```chimera
function use()
{
    total += 1
    total += 1
}

function main()
{ }
```

```chimera
function use()
{
    lock (total)
    {
        if (total > 1)
        {
            total -= 1
        }
    }
}

function main()
{ }
```

```chimera
function use()
{
    var f := () => total
    total = f()
    print(total)
}

function main()
{ }
```

```chimera
function use(): float => numbers.pi

function main()
{ }
```

```chimera each
function main(): int => 1

function main()
{
    risky3()
}

function main()
{
    print(Point.fromJson(""))
    risky3()
}

function main(): void or Fault
{
    risky3()
}

function main()
{
    try
    {
        risky3()
    }
    catch
    { }
}


struct Holder2
{
    main(): int => 1
}

function outer()
{
    function main()
    { }
    main()
}
```

```chimera
struct Wrapped<T> impl Describable
{
    inner: T
    size: int
    describe(): string => "wrapped {inner}"
}

class Counted<T impl Describable> impl Describable
{
    items: T[]
    describe(): string => items.map(item => item.describe()).join("+")
    size: int => items.length
    twice(): int => items.length * 3
}

function tell<T impl Describable>(item: T): string => "{item.describe()} {item.size} {item.twice()}"

function use()
{
    print(tell(Wrapped(inner: 1, size: 2)) + tell(Wrapped(inner: "a", size: 3)))
    print(tell(Counted(items: [origin])))
    var all: Describable[] = [
        Wrapped(inner: 2.5, size: 1),
        Counted(items: [Wrapped(inner: 1, size: 1)]),
    ]
    print(all.map(item => item.describe()).join(","))
    print(tell(all[1]))
}
```

```chimera
interface Ranked
{
    compareTo(other: int): int => other + rank
    rank: int
}

struct Rank impl Ranked
{
    rank: int
}

extension int impl Ranked
{
    rank: int => 3
}

function against<T impl Ranked>(item: T): int => item.compareTo(3)

function use()
{
    print(against(Rank(rank: 1)) + against(4))
}
```

```chimera
function nested<T>(items: T[], by: int): string
{
    var count := items.length
    function each(item: T, extra: int = by): string => "{item} {count} {extra}"
    var twice := (item: T) => () => "{each(item)} {each(item, 2)}"
    return items.map(item => twice(item)()).join(",")
}

function use()
{
    print(nested([1, 2], 3))
    print(nested(["a"], 4))
    print(nested([origin], 5))
}
```

```chimera
function same<T impl Comparable<T>>(a: T, b: T): int => a.compareTo(b)

function most<T impl Comparable<T>>(items: T[]): T =>
    items.reduce(items[0], (a, b) => a.compareTo(b) > 0 ? a : b)

function use()
{
    print(same(
        1,
        2,
    ) + same("a", "b") + same('c', 'd') + same(1.5, 2.5) + same(Level.Low, Level.High))
    print(same(origin, Point(x: 3)))
    print(most([origin, Point(x: 9)]).x + most([3, 4]))
}
```

```chimera
function told<T impl Describable>(item: T): string => "{item.describe()} {item.size} {item.twice()}"

struct Plain impl Describable
{
    size: int
    describe(): string => "plain"
}

class Held impl Describable
{
    mut size: int = 3
    describe(): string => "held {size}"
    twice(): int => 7
}

extension int impl Describable
{
    describe(): string => "int"
    size: int => 8
}

extension int[] impl Describable
{
    describe(): string => "list"
    size: int => length
}

function use()
{
    print(told(origin))
    print(told(Plain(size: 1)))
    print(told(Held()))
    print(told(3))
    print(told([1, 2]))
    var all: Describable[] = [origin, Plain(size: 2), Held(), 4, [1]]
    print(all.map(item => item.twice()).sum())
    var maybe: Describable? = Plain(size: 5)
    print(maybe?.describe() ?? "")
}
```

```chimera
class Cache<K impl Hashable, V>
{
    mut items: Map<K, V> = [:]
    mut log: string[] = []
    mut limit2: int = 0
    constructor(most: int = 5)
    {
        limit2 = most
    }
    destructor() { print("gone {log.length}") }
    find(key: K, make: (K) => V): V
    {
        var found := items[key]
        if (found != null) { return found }
        var made := make(key)
        items[key] = made
        log.push("{key}")
        return made
    }
    size: int => items.length
}

function use()
{
    var a: Cache<string, int> = Cache()
    var b: Cache<int, string[]> = Cache(most: 2)
    print(a.find("x", key => key.length) + a.size)
    print(b.find(3, key => ["{key}"]))
    print(b.find(3, key => fillWith(key, "z")))
}
```

```chimera
struct Both<A, B>
{
    first: A
    second: B
    swapped(): Both<B, A> => Both(first: second, second: first)
    with2<C>(other: C): Both<A, C> => Both(first: first, second: other)
    label(again: bool): string => again ? swapped().label(false) : "{first} {second}"
    static twin(value: A): Both<A, A> => Both(first: value, second: value)
}

function use()
{
    print(Both(first: 1, second: "b").label(true))
    print(Both(first: 1, second: "b").with2(2.5).swapped().second)
    var t: Both<bool, bool> = .twin(true)
    print(t.first)
}
```

```chimera
enum Result2<T, E impl Describable>
{
    Good(value: T)
    Bad(error: E)
    valueOr(other: T): T
    {
        switch (this)
        {
            .Good(value) => return value
            .Bad(error) =>
            {
                print(error.describe())
                return other
            }
        }
    }
    static good(value: T): Result2<T, E> => .Good(value: value)
}

function first2<T, E impl Describable>(results: Result2<T, E>[]): T? => switch (results.first)
{
    null => null
    .Good(value) => value
    .Bad(_) => null
}

function use()
{
    var a: Result2<int, Point> = .good(value: 3)
    var b: Result2<string, Point> = .Bad(error: origin)
    print(a.valueOr(1))
    print(b.valueOr("x"))
    print(first2([a]) ?? 0)
}
```

```chimera
function tryAll<T>(actions: (() => T or Fault)[]): T[]
{
    mut var done: T[] = []
    for (action, i in actions)
    {
        try
        {
            done.push(action())
        }
        catch (e: Fault)
        {
            if (e is .Broken(code) && code > i)
            {
                continue
            }
            break
        }
        finally
        {
            print(i)
        }
    }
    defer print(done.length)
    lock (total)
    {
        total += done.length
    }
    return done
}

function guarded<T>(value: T, check: (T) => bool): T or Fault
{
    if (!check(value))
    {
        throw Fault.Missing
    }
    return value
}

function use()
{
    var numbers3: (() => int or Fault)[] = [() => risky(1), () => risky(9)]
    var texts3: (() => string or Fault)[] = [() => guarded("a", text => text.length > 0)]
    print(tryAll(numbers3))
    print(tryAll(texts3))
}
```

```chimera
function walk2<T>(items: Map<string, T>, pairs: (int, T)[]): T?
{
    mut var last: T? = null
    for ((key, value), i in items)
    {
        last = value
        print("{key}{i}")
    }
    for ((n, value) in pairs) { if (n > 1) { last = value } }
    mut var (a, b) := (1, last)
    (a, b) = (a + 1, null)
    while (a > 1) { a -= 1 }
    do
    {
        a += 1
    }
    while (a < 3)
    if (last != null) { return last }
    var chosen := switch (pairs)
    {
        many when many.length > 2 => many[0]
        _ => null
    }
    if (chosen is (1, inner)) { return inner }
    return b
}

function use()
{
    print(walk2(["a": 1], [(2, 3)]))
    print(walk2(["a": "b"], []))
}
```

```chimera
function shared2<T>(value: T): T
{
    unsafe
    {
        mut var own := value
        var p := &own
        return *p
    }
}

function sent<T>(value: T): T
{
    var task := spawn shared2(value)
    return await task
}

function sized<T>(value: T, given: T[] = [value]): int => given.length

function changed<T>(box: Box<T>, value: T): Box<T> => box with { value: value }

function use()
{
    print(sent(1))
    print(sent("a"))
    print(sized(1) + sized("b", ["c", "d"]))
    print(changed(Box(value: 1), 2).get())
    print(capture(() => shared2(3)))
    print(Box<Box<int>>(value: Box(value: 1)).get().get())
}
```

```chimera
interface Stream<T>
{
    mut take2(): T?
    all(): T[] => []
}

struct Ones impl Stream<int>
{
    left: int
    mut take2(): int?
    {
        if (left == 0) { return null }
        left -= 1
        return 1
    }
    all(): int[] => [1, 1]
}

function drain<T, S impl Stream<T>>(mut stream: S, first: T): T[]
{
    mut var found := [first]
    mut var next := stream.take2()
    while (next != null)
    {
        found.push(next)
        next = stream.take2()
    }
    return found + stream.all()
}

function loops<I impl Iterator<int>>(items: I): int
{
    mut var sum := 0
    for (item, i in items)
    {
        sum += item * i
    }
    return sum
}

function use()
{
    mut var ones := Ones(left: 2)
    print(drain(mut ones, 5))
    print(loops(Countdown(left: 4)) + loops(Dial()))
    var kept: Stream<int> = Ones(left: 1)
    print(kept.all())
}
```

```chimera
class Tree2<T impl Comparable<T>>
{
    value: T
    mut left: Tree2<T>? = null
    mut right: Tree2<T>? = null
    insert(item: T)
    {
        var side := item < value ? left : right
        if (side != null)
        {
            side.insert(item)
            return
        }
        if (item < value) { left = Tree2(value: item) } else
        {
            right = Tree2(value: item)
        }
    }
    each(visit: (T) => void)
    {
        left?.each(visit)
        visit(value)
        right?.each(visit)
    }
}

function use()
{
    var numbers2 := Tree2(value: 3)
    numbers2.insert(1)
    numbers2.each(n => print(n))
    var points := Tree2(value: origin)
    points.insert(Point(x: 0))
    points.each(p => print(p.x))
}
```

```chimera
extension Point
{
    more(): int => 1
}

extension Point
{
    more(): int => 2
}
```

```chimera each
extension int? { orZero(): int => this ?? 0 }

extension() => int
{
    run(): int => this()
}

extension int[]
{
    second(): int => this[1]
}

struct Own
{
    x: int
    hashCode(): int => 1
}

enum Own
{
    One
    rawValue: int => 1
}

struct Own
{
    x: int
    toJson(): string => ""
}

@export("two words")
function shown2(): i32 => 1
```

```chimera
interface Moves
{
    mut go()
}

struct Car impl Moves
{
    go() { }
}
```

```chimera whole
function main()
{
    print("""one""")
}
```

```chimera file two_words.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera file tools.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera whole
import two_words as named

function main()
{
    print(3.squared())
}
```

```chimera file with2.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera file tools.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera whole
import with2 as named

function main()
{
    print(3.squared())
}
```

```chimera file deep/part_2.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera file tools.chi
export extension int
{
    squared(): int => this * this
}
```

```chimera whole
import deep.part_2 as named

function main()
{
    print(3.squared())
}
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import other
import other as again

function main()
{
    print(other.outside() + again.outside())
}
```
