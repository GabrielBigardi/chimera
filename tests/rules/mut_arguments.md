# `mut` arguments

A `mut` parameter is the caller's place itself, so while the call runs, nothing else may use or change that place
(10.2).

## At the call

The call says `mut` too, and gives one place only once.

```chimera
function f(mut x: int)
{ }

function main()
{
    mut var x := 1
    f(x) // error CHI0022: parameter `x` needs `mut` at the call
}
```

```chimera
function f(mut x: int, mut y: int)
{ }

function main()
{
    mut var x := 1
    f(mut x, mut x) // error CHI0022: this `mut` argument overlaps an earlier one in the call
}
```

## Arguments that overlap

`mut` arguments of one call can't share memory: the same variable, a variable and its field, or anything in the same
list. Distinct fields can ([`mut_fields.chi`](../run/mut_fields.chi)).

```chimera shared
struct Size
{
    width: int
    height: int
}

struct Box
{
    size: Size
    origin: Size
}

function f<T, U>(mut first: T, mut second: U)
{ }

function main()
{
    mut var box := Box(size: Size(width: 1, height: 2), origin: Size(width: 0, height: 0))
    mut var boxes := [box, box]
    ...
    print("{box} {boxes}")
}
```

```chimera each
f(mut box, mut box.size) // error CHI0022: this `mut` argument overlaps an earlier one in the call

f(mut box.size, mut box.size.width) // error CHI0022: this `mut` argument overlaps an earlier one in the call

f(mut box.size.width, mut box.size.width) // error CHI0022: this `mut` argument overlaps an earlier one in the call

f(mut boxes[0].size.width, mut boxes[1].size.height) // error CHI0022: this `mut` argument overlaps an earlier one in the call

f(mut boxes[0].size.width, mut boxes[0].origin.width) // error CHI0022: this `mut` argument overlaps an earlier one in the call
```

## Methods that change their value

What such a method changes is the value it's called on, so a `mut` argument can't be part of that.

```chimera shared
struct Counter
{
    count: int
    mut bump(mut extra: int)
    {
        count += 1
        extra += 10
    }
}

struct Holder
{
    counter: Counter
    spare: int
}

function main()
{
    mut var counter := Counter(count: 1)
    mut var holder := Holder(counter: counter, spare: 0)
    ...
    print("{counter} {holder}")
}
```

```chimera each
counter.bump(mut counter.count) // error CHI0022: this `mut` argument is part of the value `bump` changes

holder.counter.bump(mut holder.counter.count) // error CHI0022: this `mut` argument is part of the value `bump` changes
```

```chimera
struct Counter
{
    count: int
    mut bump(mut extra: int)
    {
        count += 1
        extra += 10
    }
}

struct Holder
{
    counter: Counter
    spare: int
    mut twice()
    {
        counter.bump(mut counter.count) // error CHI0022: this `mut` argument is part of the value `bump` changes
    }
}

function main()
{ }
```

```chimera
struct Counter
{
    count: int
    mut bump(mut extra: int)
    {
        count += 1
        extra += 10
    }
    mut again()
    {
        bump(mut count) // error CHI0022: this `mut` argument is part of the value `bump` changes
    }
}

function main()
{
    mut var counter := Counter(count: 1)
    counter.again()
    print(counter)
}
```

## Elements of lists that the call changes

Whoever is given an element of a top-level list as `mut` can't change the list, neither itself nor through a function
that it calls.

```chimera
mut var items: int[] = [1, 2, 3]

function set(mut place: int)
{
    items[0] = 5
    place = 7
}

function main()
{
    set(mut items[1])
    // error CHI0022: `set` is given an element of `items` as `mut`, but it also changes `items` by name, and one of the changes could be lost
}
```

```chimera
mut var items: int[] = [1, 2, 3]

function change()
{
    items.push(4)
}

function set(mut place: int)
{
    change()
    place = 7
}

function main()
{
    set(mut items[1])
    // error CHI0022: `set` is given an element of `items` as `mut`, but it runs `change`, which changes `items` by name, and one of the changes could be lost
}
```

```chimera
mut var items: int[] = [1, 2, 3]

function set(mut place: int)
{
    items = []
    place = 7
}

function outer(mut list: int[])
{
    set(mut list[1])
}

function main()
{
    outer(mut items)
    // error CHI0022: `outer` passes an element of `items` on to `set` as `mut`, but it also changes `items` by name, and one of the changes could be lost
}
```

```chimera
mut var items: int[] = [1, 2, 3]

function run(mut place: int, action: () => void)
{
    action()
    place = 7
}

function main()
{
    run(mut items[1], () => items.push(4))
    // error CHI0022: `run` is given an element of `items` as `mut`, but it runs `lambda`, which changes `items` by name, and one of the changes could be lost
}
```

```chimera
struct Enemy
{
    hp: int

    mut hit()
    {
        state.enemies.clear()
        hp -= 1
    }
}

struct State
{
    enemies: Enemy[]
}

mut var state: State = State([Enemy(1)])

function main()
{
    state.enemies[0].hit()
    // error CHI0022: `Enemy.hit` is given an element of `state.enemies` as `mut`, but it also changes `state.enemies` by name, and one of the changes could be lost
}
```

A list in a tuple is named in the error.

```chimera
mut var state := (items: [1, 2], count: 0)

function change(mut item: int)
{
    state.items.push(3)
    item = 9
}

function main()
{
    change(mut state.items[0])
    // error CHI0022: `change` is given an element of `state.items` as `mut`, but it also changes `state.items` by name, and one of the changes could be lost
}
```
