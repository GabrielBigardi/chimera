# Elements that are changed twice

What a call changes while it has an element (10.2).

## …, and one of the changes could be lost

```chimera
function lent(mut p: Point, n: int = refill())
{
    p.x = n
}

mut var held2 := [Point(x: 1)]

function refill(): int
{
    held2.push(Point(x: 2))
    return 1
}

function use()
{
    lent(mut held2[0])
    // error CHI0022: `lent` is given an element of `held2` as `mut`, but it runs `refill`, which changes `held2` by name, and one of the changes could be lost
}

function main()
{ }
```

```chimera
mut var twoLists := (a: [Point(x: 1)], b: [Point(x: 2)])

function both2(mut p: Point)
{
    twoLists.b.push(p)
    p.x = 1
}

function outer2(mut s: (a: Point[], b: Point[]))
{
    both2(mut s.a[0])
    both2(mut s.b[0])
}

function use()
{
    outer2(mut twoLists)
    // error CHI0022: `outer2` passes an element of `twoLists.b` on to `both2` as `mut`, but it also changes `twoLists.b` by name, and one of the changes could be lost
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
    state3.touch()
    // error CHI0022: `State3.touch` passes an element of `state3.deep.items` on to `change` as `mut`, but it also changes `state3.deep.items` by name, and one of the changes could be lost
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
    state3.pass()
    // error CHI0022: `State3.pass` passes an element of `state3.deep.items` on to `change` as `mut`, but it also changes `state3.deep.items` by name, and one of the changes could be lost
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
    state3.deep.own()
    // error CHI0022: `Deep3.own` passes an element of `state3.deep.items` on to `change` as `mut`, but it also changes `state3.deep.items` by name, and one of the changes could be lost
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
    touchAll(mut state3.deep)
    // error CHI0022: `touchAll` passes an element of `state3.deep.items` on to `change` as `mut`, but it also changes `state3.deep.items` by name, and one of the changes could be lost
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

function other3(mut n: int)
{
    state3.pair.list.clear()
    n = 1
}

function use()
{
    other3(mut state3.pair.list[0])
    // error CHI0022: `other3` is given an element of `state3.pair.list` as `mut`, but it also changes `state3.pair.list` by name, and one of the changes could be lost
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
    state.items.push(p)
    p.x = 1
}

function use()
{
    change(mut state.items[0])
    // error CHI0022: `change` is given an element of `state.items` as `mut`, but it also changes `state.items` by name, and one of the changes could be lost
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
    add2()
    p.x = 1
}

function add2()
{
    state.items.clear()
}

function use()
{
    change(mut state.items[0])
    // error CHI0022: `change` is given an element of `state.items` as `mut`, but it runs `add2`, which changes `state.items` by name, and one of the changes could be lost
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
    state = State()
    p.x = 1
}

function use()
{
    change(mut state.items[0])
    // error CHI0022: `change` is given an element of `state.items` as `mut`, but it also changes `state` by name, and one of the changes could be lost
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
    state.items[0].y = 3
    n = 1
}

function use()
{
    change(mut state.items[0].x) // error CHI0022: `change` is given an element of `state.items` as `mut`…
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

function change(mut s: State)
{
    move(mut s.items[0])
}

function move(mut p: Point)
{
    state.items.push(p)
    p.x = 2
}

function use()
{
    change(mut state)
    // error CHI0022: `change` passes an element of `state.items` on to `move` as `mut`, but it also changes `state.items` by name, and one of the changes could be lost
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

function change(mut l: Point[])
{
    outer(mut l)
}

function outer(mut l: Point[])
{
    move(mut l[0])
}

function move(mut p: Point)
{
    state.items = []
    p.x = 2
}

function use()
{
    change(mut state.items) // error CHI0022: `change` passes an element of `state.items` on to…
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

function change(mut p: Point, f: () => void)
{
    f()
    p.x = 1
}

function use()
{
    change(mut state.items[0], () => state.items.clear())
    // error CHI0022: `change` is given an element of `state.items` as `mut`, but it runs `lambda`, which changes `state.items` by name, and one of the changes could be lost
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
    [1].map(i => put(i))
}

function put(i: int): int
{
    state.index["a"] = i
    return i
}

function use()
{
    change(mut state.index["b"])
    // error CHI0022: `change` is given an element of `state.index` as `mut`, but it runs `put`, which changes `state.index` by name, and one of the changes could be lost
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

function use()
{
    function inner(mut p: Point)
    {
        state.items.push(p)
        p.x = 1
    }
    inner(mut state.items[0])
    // error CHI0022: `inner` is given an element of `state.items` as `mut`, but it also changes `state.items` by name, and one of the changes could be lost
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

extension Point
{
    mut shift()
    {
        state.items.clear()
        x = 1
    }
}

function use()
{
    state.items[0].shift()
    // error CHI0022: `Point.shift` is given an element of `state.items` as `mut`, but it also changes `state.items` by name, and one of the changes could be lost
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

mut var pair := (list: [1, 2], count: 0)

function change(mut n: int)
{
    pair.list.push(1)
    n = 1
}

function use()
{
    change(mut pair.list[0])
    // error CHI0022: `change` is given an element of `pair.list` as `mut`, but it also changes `pair.list` by name, and one of the changes could be lost
}

function main()
{ }
```

```chimera file second.chi
mut var list := [1]

export function lend()
{
    take(mut list[0])
    // error CHI0022: `take` is given an element of `list` as `mut`, but it also changes `list` by name, and one of the changes could be lost
}

function take(mut n: int)
{
    list.push(n)
    n = 1
}
```

```chimera whole
import second

function main()
{ }
```
