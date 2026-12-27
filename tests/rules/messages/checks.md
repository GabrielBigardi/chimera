# The whole program

What only shows once everything is known.

## A C callback can't throw, but this one can throw `…`

```chimera
function a()
{
    unsafe
    {
        print(callBack(n => risky(n as int) as i32, 1)) // error CHI0038: a C callback can't throw, but this one can throw `Fault`
    }
}

function main()
{ }
```

```chimera
function a()
{
    unsafe
    {
        print(callBack(n => n + 1, 1))
    }
}

function b(n: i32): i32 => unknown(n) as i32

function d2()
{
    unsafe
    {
        print(callBack(b, 1)) // error CHI0038: a C callback can't throw, but this one can throw `Fault`
    }
}

function main()
{ }
```

## An executable can't have two `main` functions

```chimera file second.chi
export function main() // error CHI0008: an executable can't have two `main` functions
{ }
```

```chimera whole
function main()
{ }
```

## `main` must return `void` or `int` and accept either no parameters or `args: string[]`

```chimera each
function main(): string => ""
// error CHI0099: `main` must return `void` or `int` and accept either no parameters or `args: string[]`

function main(args: int[]) // error CHI0099: `main` must return `void` or `int` and accept either no…
{ }

function main(a: string[], b: int) // error CHI0099: `main` must return `void` or `int` and accept either no…
{ }

function main(mut args: string[]) // error CHI0099: `main` must return `void` or `int` and accept either no…
{ }

function main(): int? => null // error CHI0099: `main` must return `void` or `int` and accept either no…
```

```chimera file second.chi
export function main(a: int)
// error CHI0099: `main` must return `void` or `int` and accept either no parameters or `args: string[]`
{ }
```

```chimera whole
import second
```

## Module name `…` breaks Chimera's naming convention

```chimera file Upper.chi
export extension int // warning CHI0300: module name `Upper` breaks Chimera's naming convention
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
import tools as named

function main()
{
    print(3.squared())
}
```

```chimera file deep/Part.chi
export extension int // warning CHI0300: module name `deep.Part` breaks Chimera's naming convention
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
import tools as named

function main()
{
    print(3.squared())
}
```

```chimera file deep/_part.chi
export extension int // warning CHI0300: module name `deep._part` breaks Chimera's naming convention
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
import deep._part as named

function main()
{
    print(3.squared())
}
```

## Import `…` isn't used

```chimera file second.chi
export function main()
{
    throw Bad.Thing
}

enum Bad impl Error
{
    Thing
}
```

```chimera whole
import second // warning CHI0301: import `second` isn't used
```

```chimera file second.chi
mut var sum := 1

export function race()
{
    print(sum)
    sum = 2 // warning CHI0304: `sum` is checked on line 5 and changed on line 6, and another task could change it in between
    var unused := 3 // warning CHI0302: variable `unused` isn't used
}

function Bad_name() // warning CHI0300: name `Bad_name` breaks Chimera's naming convention
{ }
```

```chimera whole
import second // warning CHI0301: import `second` isn't used

function main()
{ }
```

```chimera file other.chi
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

```chimera file other2.chi
export function outside()
{ }

export function inside2()
{ }

export function outside2(): int => 1
```

```chimera whole
import other // warning CHI0301: import `other` isn't used
import tools as t // warning CHI0301: import `tools` isn't used
import { outside } from other2 // warning CHI0301: import `other2` isn't used
import { inside2, outside2 } from other2
import std.fs // warning CHI0301: import `std.fs` isn't used
import std.json // warning CHI0301: import `std.json` isn't used

function main()
{
    print(outside2())
}
```

## Variable `…` isn't used

```chimera in main
print(capture(() =>
{
    for (i in [risky(1)]) // warning CHI0302: variable `i` isn't used
    { }
    return 1
}))

print(capture(() =>
{
    for (i in [1]) // warning CHI0302: variable `i` isn't used
    {
        risky3()
    }
    return 1
}))

print(capture(() =>
{
    var (x, y) := (risky(1), 2) // warning CHI0302: variable `x` isn't used
    // warning CHI0302: variable `y` isn't used
    return 1
}))

print(capture(() =>
{
    var p := Point(x: 1) with { y: risky(1) } // warning CHI0302: variable `p` isn't used
    return 1
}))

print(capture(() =>
{
    var s: Shape = .Square(side: risky(1), name: "") // warning CHI0302: variable `s` isn't used
    return 1
}))

var e: Comparable<int> = 1 // warning CHI0302: variable `e` isn't used

print(time.now())
var start := time.now // warning CHI0302: variable `start` isn't used
print(false && true || !false)
print(limit == 3 && limit > 2)
```

```chimera each
var c0 := 1 < 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 < 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 < -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 < 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 < 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 < -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' < 'y' // warning CHI0302: variable `c6` isn't used

var c0 := 1 <= 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 <= 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 <= -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 <= 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 <= 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 <= -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' <= 'y' // warning CHI0302: variable `c6` isn't used

var c0 := 1 > 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 > 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 > -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 > 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 > 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 > -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' > 'y' // warning CHI0302: variable `c6` isn't used

var c0 := 1 >= 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 >= 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 >= -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 >= 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 >= 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 >= -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' >= 'y' // warning CHI0302: variable `c6` isn't used

var c0 := 1 == 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 == 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 == -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 == 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 == 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 == -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' == 'y' // warning CHI0302: variable `c6` isn't used

var c0 := 1 != 2 // warning CHI0302: variable `c0` isn't used
var c1 := -1 != 1 // warning CHI0302: variable `c1` isn't used
var c2 := -2 != -1 // warning CHI0302: variable `c2` isn't used
var c3 := 2 != 2 // warning CHI0302: variable `c3` isn't used
var c4 := 1.5 != 1.5 // warning CHI0302: variable `c4` isn't used
var c5 := 0.0 != -0.0 // warning CHI0302: variable `c5` isn't used
var c6 := 'x' != 'y' // warning CHI0302: variable `c6` isn't used

var c0 := "k" < "l" // warning CHI0302: variable `c0` isn't used
var c1 := "k" == "k" // warning CHI0302: variable `c1` isn't used
var c2 := "é" > "e" // warning CHI0302: variable `c2` isn't used
var c3 := Level.High > Level.Low // warning CHI0302: variable `c3` isn't used
var c4 := Shape.Circle(radius: 1) == Shape.Circle(radius: 1) // warning CHI0302: variable `c4` isn't used
var c5 := Shape.Circle(radius: 1) == Shape.Circle(radius: 2) // warning CHI0302: variable `c5` isn't used
var c6 := [1, 2] == [1, 2] // warning CHI0302: variable `c6` isn't used
var c7 := [1] == [1, 2] // warning CHI0302: variable `c7` isn't used
var c8 := (1, "k") == (1, "l") // warning CHI0302: variable `c8` isn't used
var c9 := origin == Point(x: 1, y: 20) // warning CHI0302: variable `c9` isn't used
var c10 := maybeLimit == 3 // warning CHI0302: variable `c10` isn't used
var c11 := maybeLimit == null // warning CHI0302: variable `c11` isn't used
var c12 := missing == null // warning CHI0302: variable `c12` isn't used
var c13 := true == false // warning CHI0302: variable `c13` isn't used
var c14 := 1.0 / 0.0 > 1.0 // warning CHI0302: variable `c14` isn't used
var c15 := 0.0 / 0.0 == 0.0 / 0.0 // warning CHI0302: variable `c15` isn't used
```

```chimera
struct Late<T>
{
    items: T[] = []
    count: int = 0
    spare: T?
}

function use()
{
    var a: Late<int> = Late() // warning CHI0302: variable `a` isn't used
    var b := Late<int>(count: 2) // warning CHI0302: variable `b` isn't used
    var c := Late(items: [1]) // warning CHI0302: variable `c` isn't used
    var d: Late<int> = { count: 3 } // warning CHI0302: variable `d` isn't used
}
```

```chimera each
var a: int[][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][][] = []
// warning CHI0302: variable `a` isn't used

var a: f32 = 1e30 * 1e30 // warning CHI0302: variable `a` isn't used

var a := "a" + "b" == "ab" // warning CHI0302: variable `a` isn't used

var a := 1.0 / 0.0 // warning CHI0302: variable `a` isn't used

var a: Node? = null
var b := a === a // warning CHI0302: variable `b` isn't used

var a: int? // warning CHI0302: variable `a` isn't used

var a := -limit * 3 - -4 // warning CHI0302: variable `a` isn't used

var a := "{1.5} {'c'} {null} {[1]} {(1, "x")} {["k": 1]} {Level.High} {Shape.Circle(radius: 1)}"
// warning CHI0302: variable `a` isn't used

var a := [3: "a", 3: "b"]
var s: Set<int> = [1, 1]
var t := "{a} {s}" // warning CHI0302: variable `t` isn't used

var a := limit == 10 || 1 / 0 == 1 // warning CHI0302: variable `a` isn't used
```

```chimera
function changeEach(items: int[], change: (int) => int): int[] => items.map(change)

function twiceOver(f: () => int): int
{
    function g(): int => f()
    return g() + f()
}

function chosen(f: () => int, g: () => int): int => limit > 1 ? f() : 1 // warning CHI0302: variable `g` isn't used

function passes(f: () => int): int => chosen(f, () => 1) + chosen(() => 1, f)

function defaulted(n: int = unknown(1), f: () => int = () => 1): int => n + f()

function viaDefault(): int => defaulted()

function viaTwice(): int => twiceOver(() => risky(1))

function viaPasses(): int => passes(() => risky(1))

function viaMethod(): int => Stamp().press(risky(1))

function case0(): int
{
    mut var x := 1
    x = risky(1)
    return 1
}

function case1(): int
{
    names[risky(1)] = "a"
    return 1
}

function case2(): int
{
    if (risky(1) > 1)
    { }
    return 1
}

function case3(): int
{
    if (limit > 1)
    {
        risky3()
    }
    return 1
}

function case4(): int
{
    if (limit > 1)
    { }
    else
    {
        risky3()
    }
    return 1
}

function case5(): int
{
    if (limit > 1)
    { }
    else if (risky(1) > 1)
    { }
    return 1
}

function case6(): int
{
    while (risky(1) > 1)
    { }
    return 1
}

function case7(): int
{
    while (limit > 99)
    {
        risky3()
    }
    return 1
}

function case8(): int
{
    do
    {
        print(1)
    }
    while (risky(1) > 1)
    return 1
}

function case9(): int
{
    for (i in [risky(1)]) // warning CHI0302: variable `i` isn't used
    { }
    return 1
}

function case10(): int
{
    for (i in [1]) // warning CHI0302: variable `i` isn't used
    {
        risky3()
    }
    return 1
}

function case11(): int
{
    for (n in Countdown(left: risky(1))) // warning CHI0302: variable `n` isn't used
    { }
    return 1
}

function case12(): int
{
    try
    { }
    finally
    {
        risky3()
    }
    return 1
}

function case13(): int
{
    try
    {
        risky3()
    }
    catch
    { }
    return 1
}

function case14(): int
{
    try
    {
        risky3()
    }
    catch (e: Fault) // warning CHI0302: variable `e` isn't used
    {
        throw Snag.Bad
    }
    return 1
}

function case15(): int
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
}

function case16(): int
{
    switch (risky(1))
    {
        _ => { }
    }
    return 1
}

function case17(): int
{
    switch (limit)
    {
        n when risky(n) > 1 => { }
        _ => { }
    }
    return 1
}

function case18(): int
{
    switch (limit)
    {
        _ => risky3()
    }
    return 1
}

function case19(): int
{
    lock (total)
    {
        risky3()
    }
    return 1
}

function case20(): int
{
    unsafe
    {
        risky3()
    }
    return 1
}

function case21(): int
{
    var (x, y) := (risky(1), 2) // warning CHI0302: variable `x` isn't used
    // warning CHI0302: variable `y` isn't used
    return 1
}

function case22(): int
{
    var y := add(risky(1)) // warning CHI0302: variable `y` isn't used
    return 1
}

function case23(): int
{
    var y := [1, 2][risky(1)] // warning CHI0302: variable `y` isn't used
    return 1
}

function case24(): int
{
    var y := "{risky(1)}" // warning CHI0302: variable `y` isn't used
    return 1
}

function case25(): int
{
    var y := Box(value: risky(1)) // warning CHI0302: variable `y` isn't used
    return 1
}

function case26(): int
{
    var y := switch (limit) // warning CHI0302: variable `y` isn't used
    {
        n when risky(n) > 1 => 1
        _ => 2
    }
    return 1
}

function case27(): int
{
    var y := switch (limit) // warning CHI0302: variable `y` isn't used
    {
        1 => risky(1)
        _ => 2
    }
    return 1
}

function case28(): int
{
    var y := switch (risky(1)) // warning CHI0302: variable `y` isn't used
    {
        _ => 2
    }
    return 1
}

function case29(): int
{
    var y := Point(x: 1) with { y: risky(1) } // warning CHI0302: variable `y` isn't used
    return 1
}

function case30(): int
{
    var y := risky(1) as u8 // warning CHI0302: variable `y` isn't used
    return 1
}

function case31(): int
{
    var y := Node(value: risky(1)).value // warning CHI0302: variable `y` isn't used
    return 1
}

function case32(): int
{
    var y := maybeLimit?.max(risky(1)) // warning CHI0302: variable `y` isn't used
    return 1
}

function case33(): int
{
    var y := byKey["a"] ?? risky(1) // warning CHI0302: variable `y` isn't used
    return 1
}

function case34(): int
{
    var y := risky(1) is 3 // warning CHI0302: variable `y` isn't used
    return 1
}

function case35(): int
{
    var s: Shape = .Square(side: risky(1), name: "") // warning CHI0302: variable `s` isn't used
    return 1
}

function case36(): int
{
    var y := await spawn risky(1) // warning CHI0302: variable `y` isn't used
    return 1
}

function case37(): int
{
    spawn risky(1)
    return 1
}

function case38(): int
{
    var y := -risky(1) // warning CHI0302: variable `y` isn't used
    return 1
}

function case39(): int
{
    mut var k: Map<string, int> = [:]
    k["{risky(1)}"] = 1
    return 1
}

function case40(): int
{
    var y := Point.fromJson("") // warning CHI0302: variable `y` isn't used
    return 1
}

function case41(): int
{
    var y := [1].map(risky) // warning CHI0302: variable `y` isn't used
    return 1
}

function case42(): int
{
    var y := [1].filter(n => risky(n) > 1) // warning CHI0302: variable `y` isn't used
    return 1
}

function case43(): int
{
    var y := limit > 1 ? risky(1) : 2 // warning CHI0302: variable `y` isn't used
    return 1
}

function case44(): int
{
    var y := limit > 1 && risky(1) > 1 // warning CHI0302: variable `y` isn't used
    return 1
}

function case45(): int
{
    mut var l := [1]
    l.push(risky(1))
    return 1
}

function case46(): int
{
    var f := () => 1
    var y := f() // warning CHI0302: variable `y` isn't used
    return 1
}

function case47(): int
{
    function inner(): int => risky(1)
    var y := inner() // warning CHI0302: variable `y` isn't used
    return 1
}

function case48(): int
{
    function inner(): int => risky(1)
    function outer(): int => inner()
    var y := outer() // warning CHI0302: variable `y` isn't used
    return 1
}

function case49(): int
{
    var f: () => int or Snag = () => 1
    var y := f() // warning CHI0302: variable `y` isn't used
    return 1
}

function case50(): int
{
    var f: (() => int or Snag)? = null
    var y := f == null ? 1 : f() // warning CHI0302: variable `y` isn't used
    return 1
}

function case51(): int
{
    var y := apply(1, limit > 1 ? (n: int) => risky(n) : work) // warning CHI0302: variable `y` isn't used
    return 1
}

function case52(): int
{
    var y := apply(1, switch (limit) // warning CHI0302: variable `y` isn't used
    {
        1 => (n: int) => risky(n)
        _ => work
    })
    return 1
}

function case53(): int
{
    var g: ((int) => int)? = null
    var y := apply(1, g ?? ((n: int) => risky(n))) // warning CHI0302: variable `y` isn't used
    return 1
}

function case54(): int
{
    var y := apply(1, risky) // warning CHI0302: variable `y` isn't used
    return 1
}

function case55(): int
{
    var y := changeEach([1], risky) // warning CHI0302: variable `y` isn't used
    return 1
}

function case56(): int
{
    assertEqual(risky(1), 1)
    return 1
}

function case57(): int
{
    assert(risky(1) > 1)
    return 1
}

function case58(): int
{
    print(risky(1))
    return 1
}

function case59(): int
{
    print(sizeOf(int) + risky(1))
    return 1
}

function case60(): int
{
    if (limit > 1)
    {
        throw Fault.Broken(code: risky(1))
    }
    return 1
}

function main()
{ }
```

```chimera
struct Declared
{
    f: () => int or Fault
    g: (() => int or Fault)?
}

class DeclaredClass
{
    mut f: () => int or Fault
}

enum DeclaredEnum
{
    Has(f: () => int or Fault)
    None
}

function returned(): () => int or Fault => () => risky(1)

function taken(f: () => int or Fault = () => risky(2)): int => f()

interface Taker2
{
    take(f: () => int or Fault): int or Fault
}

struct Taking impl Taker2
{
    take(f: () => int or Fault): int => f()
}

function generic<T impl Taker2>(t: T): int => t.take(() => risky(1))

function case0(): int
{
    var s := Declared(f: () => risky(1), g: null)
    print(s.f())
    return 1
}

function case1(): int
{
    var s := Declared(f: () => 1, g: () => risky(1)) with { f: () => risky(2) } // warning CHI0302: variable `s` isn't used
    return 1
}

function case2(): int
{
    var c := DeclaredClass(f: () => risky(1))
    c.f = () => risky(2)
    return 1
}

function case3(): int
{
    var m: Map<string, () => int or Fault> = ["a": () => risky(1)]
    print(m.length)
    return 1
}

function case4(): int
{
    var x: (n: int, f: () => int or Fault) = (n: 1, f: () => risky(1))
    var xf := x.f
    print(xf())
    return 1
}

function case5(): int
{
    mut var l: (() => int or Fault)[] = [() => risky(1)]
    l.push(() => risky(2))
    l.insert(0, () => risky(3))
    print(l[0]())
    return 1
}

function case6(): int
{
    var a: (() => int or Fault)[2] = .filled(() => risky(1))
    print(a[0]())
    return 1
}

function case7(): int
{
    var e: DeclaredEnum = .Has(f: () => risky(1))
    print(1)
    if (e is .Has(f))
    {
        print(f())
    }
    return 1
}

function case8(): int
{
    print(returned()())
    print(taken(() => risky(1)))
    print(taken())
    return 1
}

function case9(): int
{
    var t: Taker2 = Taking()
    print(t.take(() => risky(1)))
    print(generic(Taking()))
    return 1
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
    catch (e: Fault) // warning CHI0302: variable `e` isn't used
    {
        throw Snag.Bad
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
    var f: () => int or Fault = () => risky(1) // warning CHI0302: variable `f` isn't used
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
    var f: () => int or Error = () => risky(1) // warning CHI0302: variable `f` isn't used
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
    var f := risky // warning CHI0302: variable `f` isn't used
}

function main()
{ }
```

```chimera
mut var state := State() // warning CHI0302: variable `state` isn't used

struct State
{
    items: Point[] = [Point(x: 1)]
    other: Point[] = []
    index: Map<string, int> = [:]
    maybe: int[]? = null
}

mut var pair := ([1, 2], 0)

function change(mut n: int)
{
    pair = ([1], 2)
    n = 1
}

function main()
{ }
```

```chimera
function use()
{
    var a := 1 // warning CHI0302: variable `a` isn't used
    mut var b := 2
    b = 3
    mut var c: int[] = []
    c.push(1)
    var d := Node(value: 1)
    d.next = null
    var _ := 3
    var e := work // warning CHI0302: variable `e` isn't used
}

function main()
{ }
```

```chimera
function use()
{
    for (i in 0..<3) // warning CHI0302: variable `i` isn't used
    { }
    for (x, i in [1]) // warning CHI0302: variable `i` isn't used
    {
        print(x)
    }
    for ((k, v) in byKey) // warning CHI0302: variable `v` isn't used
    {
        print(k)
    }
    for ((_, v) in byKey) // warning CHI0302: variable `v` isn't used
    { }
    for (n in Countdown(left: 1)) // warning CHI0302: variable `n` isn't used
    { }
    for (n, i in Countdown(left: 1)) // warning CHI0302: variable `n` isn't used
    {
        print(i)
    }
}

function main()
{ }
```

```chimera
function use()
{
    var (a, b) := (1, 2) // warning CHI0302: variable `b` isn't used
    print(a)
    mut var x := 1
    mut var y := 2
    (x, y) = (y, x)
    mut var z := 1
    (z, _) = (2, 3)
}

function main()
{ }
```

```chimera
function use()
{
    switch (shapes[0])
    {
        .Circle(r) => { } // warning CHI0302: variable `r` isn't used
        .Square(side, name) => print(name) // warning CHI0302: variable `side` isn't used
        _ => { }
    }
    if (shapes[0] is .Circle(r2)) // warning CHI0302: variable `r2` isn't used
    { }
    if (shapes[0] is .Circle(r3) && r3 > 1.0)
    { }
    var v := switch (limit) // warning CHI0302: variable `v` isn't used
    {
        n => 1 // warning CHI0302: variable `n` isn't used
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
        risky3()
    }
    catch (e: Fault) // warning CHI0302: variable `e` isn't used
    { }
}

function main()
{ }
```

```chimera
function use()
{
    var f := (n: int) => 1 // warning CHI0302: variable `n` isn't used
    // warning CHI0302: variable `f` isn't used
    var g := () => limit // warning CHI0302: variable `g` isn't used
    print([1].map(n => 2)) // warning CHI0302: variable `n` isn't used
    print([1].map(_ => 2))
    var outside := 3
    var h := () => outside
    print(h())
    var used := 1
    var k := () => // warning CHI0302: variable `k` isn't used
    {
        var used2 := used // warning CHI0302: variable `used2` isn't used
    }
}

function main()
{ }
```

```chimera
function use()
{
    function inner(a: int, b: int): int => a // warning CHI0302: variable `b` isn't used
    function unusedInner() // warning CHI0302: variable `unusedInner` isn't used
    { }
    print(inner(1, 2))
}

function main()
{ }
```

```chimera
function use()
{
    unsafe
    {
        mut var n := 1
        var p := &n // warning CHI0302: variable `p` isn't used
        mut var m := 1
        var q := &m
        *q = 2
    }
}

function main()
{ }
```

```chimera
function params(a: int, mut b: int, c: int = 1): int // warning CHI0302: variable `a` isn't used
// warning CHI0302: variable `c` isn't used
{
    b = 2
    return 1
}

struct Methods
{
    a: int
    use(n: int): int => 1 // warning CHI0302: variable `n` isn't used
    constructor(a: int, other: int) { this.a = a } // warning CHI0302: variable `other` isn't used
}

function main()
{ }
```

```chimera
struct Generic<T>
{
    value: T
    map2<U>(change: (T) => U): Generic<U> => Generic(value: change(value))
}

function use(): int => Generic(value: 3).map2(n => 4).value // warning CHI0302: variable `n` isn't used

function main()
{ }
```

```chimera each
function main(args: string[]) // warning CHI0302: variable `args` isn't used
{ }
```

```chimera
function deepen<T>(value: T, more: bool): string =>
    more ? deepen("s", false) + deepen(1.5, false) : "{value}"

function ping<T>(value: T, n: int): int => n == 0 ? 0 : pong((value, n), n)

function pong<T>(value: T, n: int): int => 1 // warning CHI0302: variable `value` isn't used
// warning CHI0302: variable `n` isn't used

function use()
{
    print(deepen(1, true))
    print(ping("a", 2))
}
```

```chimera
function outer<T>(value: T): int
{
    function inner(other: T): int => 1 // warning CHI0302: variable `other` isn't used
    return inner(value)
}

function use(): int => outer(1) + outer("a")
```

```chimera
function maybe<T>(value: T): T? => value

function use()
{
    var a := maybe<int?>(1) // warning CHI0302: variable `a` isn't used
}
```

```chimera
struct Maybe2<T>
{
    value: T?
}

var twice3: Maybe2<int?>? = null // warning CHI0302: variable `twice3` isn't used
```

## Name `…` breaks Chimera's naming convention

```chimera
class Base
{
    mut items: Box<int>[] = [Box(value: limit)]
    mut other: Base? = Base2()
    name: string = "n{limit}"
}

function Base2(): Base? => null // warning CHI0300: name `Base2` breaks Chimera's naming convention

function use(): Base => Base()

function use2(): Base => Base(name: "a", items: [])
```

```chimera
enum Named
{
    Fine
    Bad_method(): int => 1 // warning CHI0300: name `Bad_method` breaks Chimera's naming convention
    static Other_one: int => 2 // warning CHI0300: name `Other_one` breaks Chimera's naming convention
}

struct Named2
{
    a: int
    static Under_score(): int => 1 // warning CHI0300: name `Under_score` breaks Chimera's naming convention
}

function main()
{ }
```

```chimera
struct lower // warning CHI0300: name `lower` breaks Chimera's naming convention
{
    Upper: int = 1 // warning CHI0300: name `Upper` breaks Chimera's naming convention
    fine: int = 2
    _odd: int = 3 // warning CHI0300: name `_odd` breaks Chimera's naming convention
    two_words: int = 4 // warning CHI0300: name `two_words` breaks Chimera's naming convention
}

function main()
{ }
```

```chimera
enum bad_enum // warning CHI0300: name `bad_enum` breaks Chimera's naming convention
{
    lowerCase // warning CHI0300: name `lowerCase` breaks Chimera's naming convention
    Fine(Upper: int, ok: int) // warning CHI0300: name `Upper` breaks Chimera's naming convention
    Two_Words // warning CHI0300: name `Two_Words` breaks Chimera's naming convention
}

function main()
{ }
```

```chimera
interface shape2 // warning CHI0300: name `shape2` breaks Chimera's naming convention
{
    Area(): int // warning CHI0300: name `Area` breaks Chimera's naming convention
    Size: int
    fine(): int
}

function main()
{ }
```

```chimera
class nodeKind // warning CHI0300: name `nodeKind` breaks Chimera's naming convention
{
    mut Value: int // warning CHI0300: name `Value` breaks Chimera's naming convention
    static var Made: int = 1 // warning CHI0300: name `Made` breaks Chimera's naming convention
    Grow(): int => Value // warning CHI0300: name `Grow` breaks Chimera's naming convention
    Half: int => 1 // warning CHI0300: name `Half` breaks Chimera's naming convention
}

function main()
{ }
```

```chimera
extension Point
{
    Bigger(): int => 1 // warning CHI0300: name `Bigger` breaks Chimera's naming convention
}

extension int
{
    static Bad: int => 1 // warning CHI0300: name `Bad` breaks Chimera's naming convention
}

function main()
{ }
```

```chimera
function Do_it(BadParam: int, _: int, ok2: int): int // warning CHI0300: name `Do_it` breaks Chimera's naming convention
// warning CHI0300: name `BadParam` breaks Chimera's naming convention
{
    var Local := BadParam + ok2 // warning CHI0300: name `Local` breaks Chimera's naming convention
    mut var my_name := Local // warning CHI0300: name `my_name` breaks Chimera's naming convention
    my_name += 1
    return my_name
}

function main()
{ }
```

```chimera
var Global := 3 // warning CHI0300: name `Global` breaks Chimera's naming convention
// warning CHI0302: variable `Global` isn't used
mut var other_global := 4 // warning CHI0300: name `other_global` breaks Chimera's naming convention
// warning CHI0302: variable `other_global` isn't used
export var Exported := 5 // warning CHI0300: name `Exported` breaks Chimera's naming convention
export var unusedButExported := 6
var unusedGlobal := 7 // warning CHI0302: variable `unusedGlobal` isn't used

function main()
{ }
```

```chimera
@extern("C")
function strlen(text: u8*): usize

@extern("C")
function Bad_name(text: u8*): usize // warning CHI0300: name `Bad_name` breaks Chimera's naming convention

@extern("C", "Bad_name2")
function badName2(text: u8*): usize

function main()
{ }
```

```chimera
test "Names"
{
    var Bad := 1 // warning CHI0300: name `Bad` breaks Chimera's naming convention
    // warning CHI0302: variable `Bad` isn't used
}

function main()
{ }
```
