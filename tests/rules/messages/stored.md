# Stored functions

Where functions that can throw are kept (16.9).

## This function can throw …, but `…` keeps the one it's given, and the type of `…` doesn't declare that

```chimera
function keep(f: () => int): Box<() => int> => Box(value: f)

function call(f: () => int): int => f()

function deep(f: () => int): Box<() => int> => keep(f)

function maybe(f: (() => int)? = null): int => f == null ? 0 : f()

function use()
{
    keep(() => risky(1))
    // error CHI0026: this function can throw `Fault`, but `keep` keeps the one it's given, and the type of `f` doesn't declare that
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
    deep(() => risky(1))
    // error CHI0026: this function can throw `Fault`, but `deep` keeps the one it's given, and the type of `f` doesn't declare that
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
    keep(limit > 1 ? () => risky(1) : () => 2) // error CHI0026: this function can throw `Fault`, but `keep` keeps the…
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
    keep(switch (limit) // error CHI0026: this function can throw `Fault`, but `keep` keeps the…
    {
        1 => () => risky(1)
        _ => () => 1
    })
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
    keep(local) // error CHI0026: this function can throw `Fault`, but `keep` keeps the…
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
    var g: (() => int)? = null
    keep(g ?? (() => risky(1))) // error CHI0026: this function can throw `Fault`, but `keep` keeps the…
}

function main()
{ }
```

```chimera file second.chi
export function made(): int => kept(() => throw Bad.Thing)
// error CHI0026: this function can throw `Bad`, but `kept` keeps the one it's given, and the type of `f` doesn't declare that

function kept(f: () => int): int
{
    var g := f
    return g()
}

enum Bad impl Error
{
    Thing
}
```

```chimera whole
import second

function main()
{ }
```

## This function can throw …, which the type it's … as doesn't declare

```chimera
function use()
{
    if (limit > 1)
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
}

function main()
{ }
```

```chimera
function use()
{
    if (limit > 1)
    { }
    else
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
}

function main()
{ }
```

```chimera
function use()
{
    while (limit > 99)
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
}

function main()
{ }
```

```chimera
function use()
{
    for (i in [1])
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
        print(risky(1))
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
    catch
    { }
}

function main()
{ }
```

```chimera
function use()
{
    try
    {
        print(risky(1))
    }
    catch
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    finally
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
        1 => { }
        _ =>
        {
            var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's…
        }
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
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
}

function main()
{ }
```

```chimera
function use()
{
    unsafe
    {
        var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    }
}

function main()
{ }
```

```chimera
function dflt(b: Box<() => int> = Box(value: () => risky(1)))
// error CHI0026: this function can throw `Fault`, which the type it's…
{ }

function main()
{ }
```

```chimera
interface Taker3
{
    take(f: () => int): int
}

function given<T impl Taker3>(t: T): int => t.take(() => risky(1))
// error CHI0026: this function can throw `Fault`, which the type it's passed as doesn't declare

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
    var f := () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    var f: () => int = () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var f: () => int or Snag = () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    mut var f := () => 1
    f = () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    var b := Box(value: () => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var l := [() => 1]
    var m := [() => risky(1)] // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    mut var l: (() => int)[] = []
    l.push(() => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    mut var l: (() => int)[] = []
    l.insert(0, () => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    var t := (1, () => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    var m := ["a": () => risky(1)] // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var f := local // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    print(f())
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
    var arr: (() => int)[2] = .filled(() => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var s := Stamp(press: n => risky(n)) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var s := Stamp() with { press: n => risky(n) } // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var c := Cell(value: () => 1)
    c.value = () => risky(1) // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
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
    var c := Cell(value: () => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var tree := Tree.Leaf(value: () => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's…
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
    var f := (g: () => int) => keep(g)
    f(() => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's passed as doesn't declare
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
    var f := (g: () => int) => g()
    f(() => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's passed as doesn't declare
}

function main()
{ }
```

```chimera
function a(): int or Snag
{
    var f := () => // error CHI0026: this function can throw `Fault`, which the type it's stored as doesn't declare
    {
        throw Fault.Missing
    }
    return 1
}

function main()
{ }
```

```chimera
function a(r: Resettable, f: () => int)
{
    print(f())
}

interface Taker
{
    take(f: () => int): int
}

function b(t: Taker): int => t.take(() => risky(1)) // error CHI0026: this function can throw `Fault`, which the type it's…

function main()
{ }
```
