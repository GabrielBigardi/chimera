# The lock

What a statement does while it holds it (17.6).

## `…` can wait while this `lock` is held, which stalls every task that needs it

```chimera
function use()
{
    lock (total)
    {
        time.sleep(1) // warning CHI0303: `sleep` can wait while this `lock` is held, which stalls every task that needs it
        total = 1
    }
}

function main()
{ }
```

```chimera
function use()
{
    lock (total)
    {
        slow() // warning CHI0303: `slow` can wait while this `lock` is held, which stalls every task that needs it
    }
}

function slow()
{
    fs.exists("a")
}

function main()
{ }
```

## This statement waits for a task while it uses a protected variable

```chimera
function use()
{
    total += await spawn work(1) // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    total = await spawn work(1) // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    var n := total + await spawn work(1) // error CHI0019: this statement waits for a task while it uses a protected variable
    print(n)
}

function main()
{ }
```

```chimera
function use()
{
    if (total > await spawn work(1)) // error CHI0019: this statement waits for a task while it uses a protected variable
    { }
}

function main()
{ }
```

```chimera
function use()
{
    names[await spawn work(1)] = "a" // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    names.push("{await spawn work(1)}") // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    print(add(total, await spawn work(1))) // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    mut var local := [1]
    local[await spawn work(1)] = total // error CHI0019: this statement waits for a task while it uses a protected variable
    print(local)
}

function main()
{ }
```

```chimera
function use()
{
    names[await spawn work(1)] += "a" // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
function use()
{
    (names[await spawn work(1)], _) = ("a", 1) // error CHI0019: this statement waits for a task while it uses a…
}

function main()
{ }
```

```chimera
function use()
{
    (total, names[await spawn work(1)]) = (1, "a") // error CHI0019: this statement waits for a task while it uses a…
}

function main()
{ }
```

```chimera
function use()
{
    (total, _) = (await spawn work(1), total) // error CHI0019: this statement waits for a task while it uses a…
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    entries4[await spawn work(1)] = 1 // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    entries4[await spawn work(1)] += 1 // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    spare4[await spawn work(1)] ??= 1 // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    holders4[0].items[await spawn work(1)] = 1 // error CHI0019: this statement waits for a task while it uses a…
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    holders4[0].total = await spawn work(1) // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

```chimera
shared class Holder4
{
    mut items: int[]
    mut total: int
}

mut var holders4: Holder4[] = []
mut var entries4: Map<int, int> = [:]
mut var spare4: int?[] = [null]

function use()
{
    holders4[await spawn work(1)].total += 1 // error CHI0019: this statement waits for a task while it uses a protected variable
}

function main()
{ }
```

## `…` can wait while this statement holds the lock of a protected variable

```chimera
function use()
{
    total = slow() // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable
}

function slow(): int => fs.exists("a") ? 1 : 2

function main()
{ }
```

```chimera
function use()
{
    print(total + slow()) // warning CHI0303: `slow` can wait while this statement holds the lock of a protected variable
}

function slow(): int
{
    print(await spawn work(1))
    return 1
}

function main()
{ }
```

```chimera
function use()
{
    if (fs.exists("a") && total > 1)
    // warning CHI0303: `exists` can wait while this statement holds the lock of a protected variable
    { }
}

function main()
{ }
```

```chimera
shared class Holder5
{
    mut items: int[]
    mut total: int
}

mut var holders5: Holder5[] = []
mut var entries5: Map<int, int> = [:]
mut var spare5: int?[] = [null]

function slow5(): int => await spawn work(1)

function wait0()
{
    mut var local := [1]
    names[slow5()] = "a" // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait1()
{
    mut var local := [1]
    names[slow5()] += "a" // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait2()
{
    mut var local := [1]
    local[slow5()] = total // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait3()
{
    mut var local := [1]
    local[slow5()] = 1
    print(local)
}

function wait4()
{
    mut var local := [1]
    entries5[slow5()] = 1 // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait5()
{
    mut var local := [1]
    entries5[slow5()] += slow5() // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait6()
{
    mut var local := [1]
    spare5[slow5()] ??= 1 // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait7()
{
    mut var local := [1]
    holders5[0].total = slow5() // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait8()
{
    mut var local := [1]
    holders5[slow5()].items[slow5()] = 1 // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    print(local)
}

function wait9()
{
    mut var local := [1]
    (names[slow5()], _) = ("a", 1)
    // warning CHI0303: `slow5` can wait while this statement holds the lock of a protected variable
    print(local)
}

function wait10()
{
    mut var local := [1]
    (local[slow5()], _) = (total, 1) // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    print(local)
}

function wait11()
{
    mut var local := [1]
    (local[slow5()], total) = (1, 2) // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    print(local)
}

function wait12()
{
    mut var local := [1]
    (local[slow5()], _) = (1, 2)
    print(local)
}

function wait13()
{
    mut var local := [1]
    (total, _) = (slow5(), 1)
    print(local)
}

function wait14()
{
    mut var local := [1]
    (total, local[slow5()]) = (slow5(), slow5()) // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    print(local)
}

function wait15()
{
    mut var local := [1]
    (local[slow5()], local[await spawn work(1)]) = (total, 1)
    print(local)
}

function wait16()
{
    mut var local := [1]
    (local[await spawn work(1)], local[slow5()], total) = (1, 2, 3)
    print(local)
}

function wait17()
{
    mut var local := [1]
    (local[await spawn work(1)], names[slow5()]) = (1, "a")
    // warning CHI0303: `slow5` can wait while this statement holds the lock of…
    print(local)
}

function wait18()
{
    mut var local := [1]
    lock (total)
    {
        local[slow5()] = total
        // warning CHI0303: `slow5` can wait while this `lock` is held, which stalls every task that needs it
    }
    print(local)
}

function main()
{ }
```

## `…` is checked on line … and changed on line …, and another task could change it in between

```chimera
mut var grid: Map<string, int[]> = [:]

function use()
{
    print(total)
    try
    {
        print(1)
    }
    finally
    {
        total = 1 // warning CHI0304: `total` is checked…
    }
}

function use2()
{
    print(names.length)
    grid[names[0]] = [1]
    names = [] // warning CHI0304: `names` is checked…
}

function use3()
{
    total += 1
    total = 2
}

function use4()
{
    mut var own := [1]
    print(own.length)
    own.push(2)
    swap(mut own[0], mut total)
    total = 1
}

function main()
{ }
```

```chimera
mut var state2 := State2()

struct State2
{
    items: Point[] = [Point(x: 1)]
    index: Map<string, int> = [:]
    mut touch() { items[0].x = 1 }
}

function case0()
{
    names["{total}".length] = "a"
    total = 1 // warning CHI0304: `total` is checked…
}

function case1()
{
    names[total] = "a"
    names[total] = "b"
    total = 2 // warning CHI0304: `total` is checked…
}

function case2()
{
    print(total)
    total += total // warning CHI0304: `total` is checked…
    total -= 1
}

function case3()
{
    print(total)
    lock (total)
    {
        total = 1
        print(total)
        lock (names)
        {
            names = []
        }
    }
    total = 2 // warning CHI0304: `total` is checked…
}

function case4()
{
    state2.items[total].x = 1
    print(state2.items.length)
    state2.items[0].x = total // warning CHI0304: `state2` is checked…
    total = 3 // warning CHI0304: `total` is checked…
}

function case5()
{
    print(state2.items.length)
    state2.touch() // warning CHI0304: `state2` is checked…
    state2.items = []
}

function case6()
{
    print(names.length)
    changeAll(mut names, "a") // warning CHI0304: `names` is checked…
}

function case7()
{
    if (limit > 1)
    {
        print(total)
    }
    else
    {
        total = 1 // warning CHI0304: `total` is checked…
    }
    total = 2
}

function case8()
{
    print(limit)
    mut var n := 1
    n = 2
    print(origin.x)
}

function case9()
{
    print(total)
    mut var n := 1
    swap(mut total, mut n) // warning CHI0304: `total` is checked…
}

function case10()
{
    print(names)
    names.append(["a"]) // warning CHI0304: `names` is checked…
    print(names)
    names.removeAt(0)
}

function case11()
{
    print(state2.index["{total}"] ?? 0)
    state2.index["{total}"] = 1 // warning CHI0304: `state2` is checked…
    total = 1 // warning CHI0304: `total` is checked…
}

function case12()
{
    total = names.length
    names = ["{total}"] // warning CHI0304: `names` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    if (total > 1)
    {
        total -= 1 // warning CHI0304: `total` is checked…
    }
}

function main()
{ }
```

```chimera
function use()
{
    if (total > 1)
    {
        print(1)
    }
    else
    {
        total = 3 // warning CHI0304: `total` is checked…
    }
}

function main()
{ }
```

```chimera
function use()
{
    var n := total
    total = n + 1 // warning CHI0304: `total` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    var n := total // warning CHI0302: variable `n` isn't used
    total += 1 // warning CHI0304: `total` is checked…
    total += 1
}

function main()
{ }
```

```chimera
function use()
{
    while (total > 1)
    {
        total -= 1 // warning CHI0304: `total` is checked…
    }
}

function main()
{ }
```

```chimera
function use()
{
    for (name in names)
    {
        names.push(name) // warning CHI0304: `names` is checked…
    }
}

function main()
{ }
```

```chimera
function use()
{
    for (name in names)
    {
        print(name)
    }
    names = [] // warning CHI0304: `names` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    switch (total)
    {
        1 => total = 2 // warning CHI0304: `total` is checked…
        _ => names = []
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
        1 when total > 3 => total = 2 // warning CHI0304: `total` is checked…
        _ => { }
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
        print(total + risky(1))
    }
    catch
    {
        total = 1 // warning CHI0304: `total` is checked…
    }
    finally
    {
        names.clear()
    }
}

function main()
{ }
```

```chimera
function use()
{
    print(names.length)
    lock (names)
    {
        names.push("a")
    }
    print(names.length)
    names.push("b") // warning CHI0304: `names` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    print(total)
    mut var n := 1
    swap(mut n, mut total) // warning CHI0304: `total` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    print(names[0])
    names[0] = "a" // warning CHI0304: `names` is checked…
    names[0] += "b"
}

function main()
{ }
```

```chimera
function use()
{
    var (a, b) := (total, 1)
    print(a + b)
    total = a // warning CHI0304: `total` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    print(Point.made)
    Point.made = 1 // warning CHI0304: `made` is checked…
    print(maybeTotal ?? 0)
    maybeTotal ??= 1 // warning CHI0304: `maybeTotal` is checked…
}

function main()
{ }
```

```chimera
test "races"
{
    print(total)
    total = 1 // warning CHI0304: `total` is checked…
}

function main()
{ }
```

```chimera
function use()
{
    print(byKey["a"])
    var n := total
    if (n > 1)
    {
        return
    }
    lock (total)
    {
        lock (names)
        {
            total = names.length
        }
    }
    total = n // warning CHI0304: `total` is checked…
}

function main()
{ }
```

```chimera
mut var low4 := 1
mut var high4 := 2

function slow4(): int => await spawn work(1)

function step0()
{
    (low4, high4) = (high4, low4)
}

function step1()
{
    (low4, high4) = (high4, low4)
    (low4, high4) = (high4, low4)
}

function step2()
{
    (names[0], names[1]) = (names[1], names[0])
}

function step3()
{
    (names[low4], low4) = ("a", 2)
}

function step4()
{
    mut var local := [1]
    (local[await spawn work(1)], low4) = (1, low4 + 1) // warning CHI0304: `low4` is checked…
    print(local)
}

function step5()
{
    mut var local := [1]
    (local[await spawn work(1)], low4, high4) = (1, high4, low4) // warning CHI0304: `low4` is checked…
    // warning CHI0304: `high4` is checked…
    print(local)
}

function step6()
{
    mut var local := [1]
    (local[await spawn work(1)], _) = (low4, 1)
    print(local)
}

function step7()
{
    (low4, high4) = (await spawn work(1), 2)
}

function step8()
{
    if (low4 > 1)
    {
        (low4, high4) = (high4, low4) // warning CHI0304: `low4` is checked…
    }
}

function step9()
{
    mut var local := [1]
    (local[0],
        local[low4],
        high4) = (low4, 1, 2)
    low4 = 3 // warning CHI0304: `low4` is checked…
    high4 = 4
    print(local)
}

function step10()
{
    lock (low4, high4)
    {
        (low4, high4) = (high4, low4)
    }
}

function step11()
{
    (low4, _) = (total + slow4(), 1)
    // warning CHI0303: `slow4` can wait while this statement holds the lock of a protected variable
    (names[slow4()], _) = ("a", 1)
    // warning CHI0303: `slow4` can wait while this statement holds the lock of a protected variable
}

function main()
{ }
```
