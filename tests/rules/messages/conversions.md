# Conversions

What fits where (6.5, 7.13).

## This value can't be stored as an interface value

```chimera in main
var h: Hashable = 1 // error CHI0099: this value can't be stored as an interface value

var e: Equatable = 1 // error CHI0099: this value can't be stored as an interface value
```

## `…` can't convert automatically to `…`

```chimera in main
print([1, 2, limit as float]) // error CHI0021: `float` can't convert automatically to `int`

Cell<int>(value: "a") // error CHI0021: `string` can't convert automatically to `int`

var d: Describable = origin
var e: Resettable = d // error CHI0021: `Describable` can't convert automatically to `Resettable`

var n: int = add // error CHI0021: `(int, int, int) => int` can't convert automatically to `int`

var a: int[3] = [1, 2, 3]
print(a[0..<1]) // error CHI0021: `range` can't convert automatically to `int`

var d: Describable? = 3 // error CHI0021: `int` can't convert automatically to `Describable?`

var d: Describable? = null
var e: Describable = d // error CHI0021: `Describable?` can't convert automatically to `Describable`

print([1].filter(n => n)) // error CHI0021: `int` can't convert automatically to `bool`

print(3.max("a")) // error CHI0021: `string` can't convert automatically to `int`

switch (names)
{
    1 => { } // error CHI0021: `int` can't convert automatically to `string[]`
    _ => { }
}

mut var l: int[] = []
changeAll(mut l, "a") // error CHI0021: `string` can't convert automatically to `int`

mut var m := [1: 2]
m[1] = "a" // error CHI0021: `string` can't convert automatically to `int`
m["a"] = 1 // error CHI0021: `string` can't convert automatically to `int`
m[1] = 3

var a: int[] = [1, 2.5] // error CHI0021: `float` can't convert automatically to `int`

names["a"] = "b" // error CHI0021: `string` can't convert automatically to `int`

names[0] = 3 // error CHI0021: `int` can't convert automatically to `string`

var a: int = "text" // error CHI0021: `string` can't convert automatically to `int`

var a: int = 1.5 // error CHI0021: `float` can't convert automatically to `int`

var a: i32 = limit // error CHI0021: `int` can't convert automatically to `i32`

add("a") // error CHI0021: `string` can't convert automatically to `int`

Point("a") // error CHI0021: `string` can't convert automatically to `int`

fillWith<string>(1, 2) // error CHI0021: `int` can't convert automatically to `string`

var d: Describable = 3 // error CHI0021: `int` can't convert automatically to `Describable`

var d: Describable = Node(value: 1) // error CHI0021: `Node` can't convert automatically to `Describable`

var f: (int) => int = n => "a" // error CHI0021: `string` can't convert automatically to `int`

var l := [1, "a"] // error CHI0021: `string` can't convert automatically to `int`

var m := [1: 1, "a": 2] // error CHI0021: `string` can't convert automatically to `int`

print([1]["a"]) // error CHI0021: `string` can't convert automatically to `int`

print(byKey[1]) // error CHI0021: `int` can't convert automatically to `string`

switch (limit)
{
    "a" => { } // error CHI0021: `string` can't convert automatically to `int`
    _ => { }
}

unsafe
{
    callBack(3, 3) // error CHI0021: `int` can't convert automatically to `(i32) => i32`
}

panic(3) // error CHI0021: `int` can't convert automatically to `string`

assert(3) // error CHI0021: `int` can't convert automatically to `bool`

function local<T>(a: T): T => a
print(local(1)) // error CHI0021: `int` can't convert automatically to `T`

function local(a: int = "b") // error CHI0021: `string` can't convert automatically to `int`
{ }
local()

print([1, 2, null]) // error CHI0021: `null` can't convert automatically to `int`

print(names[0].length + names["a"]) // error CHI0021: `string` can't convert automatically to `int`

function twice<T>(value: T): T => value
print(twice(1)) // error CHI0021: `int` can't convert automatically to `T`

function wrap<T>(value: T): T[] => [value]
print(wrap("a")) // error CHI0021: `string` can't convert automatically to `T`
```

```chimera each
function end(): int
{
    return missing // error CHI0021: `string?` can't convert automatically to `int`
    print(1)
}
```

```chimera
function h<T>(b: Box<T>, other: T): T => other

function use()
{
    print(h(Box(value: 1), 2))
    print(h(Box(value: "a"), 2)) // error CHI0021: `int` can't convert automatically to `string`
    print(h(b: Box(value: 1.5), other: 2))
    print(h<string>(Box(value: "a"), "b"))
    print(h<float>(Box(value: 1), 1))
}
```

```chimera
function pair<A, B>(a: A, b: B, join: (A, B) => string): string => join(a, b)

function use()
{
    print(pair(1, "a", (a, b) => "{a}{b}"))
    print(pair(1, "a", (a, b) => a)) // error CHI0021: `int` can't convert automatically to `string`
    print(pair(join: (a: int, b: int) => "", a: 1, b: 2))
}
```

```chimera
struct Self
{
    a: int = "b" // error CHI0021: `string` can't convert automatically to `int`
    b: int = missing
    c: int = 3
}

function use(): Self => Self()
```

```chimera each
function something2(): int => "a" // error CHI0021: `string` can't convert automatically to `int`

function thrown(): int or Fault
{
    throw Fault.Broken(code: "a") // error CHI0021: `string` can't convert automatically to `int`
}

function defaults2(a: int, b: int = a * 2, c: int = "d") // error CHI0021: `string` can't convert automatically to `int`
{ }

enum Coded: int
{
    A = 1 + 2
    B
    C = "a" // error CHI0021: `string` can't convert automatically to `int`
}
```

## This function doesn't match the expected parameter and return types

```chimera in main
print([1].reduce(0, add)) // error CHI0021: this function doesn't match the expected parameter and return types

print([1].map("a")) // error CHI0021: this function doesn't match the expected parameter and return types

print([1].filter(add)) // error CHI0021: this function doesn't match the expected parameter and return types

apply(3, swap) // error CHI0021: this function doesn't match the expected parameter and return types

later(() => 1, (n: string) => 1) // error CHI0021: this function doesn't match the expected parameter and return types

var f: (string) => int = work // error CHI0021: this function doesn't match the expected parameter and return types

var f: (int) => string = work // error CHI0021: this function doesn't match the expected parameter and return types

var f: (int, int) => void = swap // error CHI0021: this function doesn't match the expected parameter and return types

var f: (string) => int = add // error CHI0021: this function doesn't match the expected parameter and return types
```

## Values of type `…` and `…` aren't compatible

```chimera in main
var s: string = switch (limit) // error CHI0021: values of type `int` and `string` aren't compatible
{
    1 => 1
    _ => "a"
}

var x := limit > 1 ? 1 : "a" // error CHI0021: values of type `int` and `string` aren't compatible

print(limit == "a") // error CHI0021: values of type `int` and `string` aren't compatible

print(Point(x: 1) < Node(value: 1)) // error CHI0021: values of type `Point` and `Node` aren't compatible

var v := switch (limit) // error CHI0021: values of type `int` and `string` aren't compatible
{
    1 => 2
    _ => "a"
}

assertEqual(1, "a") // error CHI0021: values of type `int` and `string` aren't compatible
```

## A list can only be added to another list

```chimera in main
print(2 + [1]) // error CHI0099: a list can only be added to another list

print([1] + 2) // error CHI0099: a list can only be added to another list
```

## A string can't be added to a non-string

```chimera in main
print(1 + "a") // error CHI0020: a string can't be added to a non-string

print("a" + 1) // error CHI0020: a string can't be added to a non-string
```

## Operator `…` needs numeric operands

```chimera in main
print(1 + true) // error CHI0099: operator `+` needs numeric operands

print(true + false) // error CHI0099: operator `+` needs numeric operands

print("a" * 2) // error CHI0099: operator `*` needs numeric operands

unsafe
{
    mut var n := 1
    var p := &n
    print(p + 1.5) // error CHI0099: operator `+` needs numeric operands
    p["a"] = 3 // error CHI0021: `string` can't convert automatically to `int`
}
```

```chimera each
var nothing := 1.0 % "a" // error CHI0099: operator `%` needs numeric operands
```

## Shifts require integers

```chimera in main
print(1 << 2.5) // error CHI0099: shifts require integers
```

```chimera each
var odd := 2.0 << 1.0 // error CHI0099: shifts require integers
```

## Bitwise and wrapping operators require integers

```chimera in main
print(1.5 & 2) // error CHI0099: bitwise and wrapping operators require integers
```

```chimera each
var odd := 1.5 & 2.5 // error CHI0099: bitwise and wrapping operators require integers

var odd := 1.5 &+ 2.5 // error CHI0099: bitwise and wrapping operators require integers
```

## `===` asks whether two references are the same object, so it needs class instances

```chimera in main
print(null === 3) // error CHI0016: `===` asks whether two references are the same object, so it needs class instances

print(null === find())
print(find() === 1) // error CHI0016: `===` asks whether two references are the same object, so it needs class instances
print(find() !== null)
print(origin === origin) // error CHI0016: `===` asks whether two references are the same object, so it needs class instances

print(1 === 2) // error CHI0016: `===` asks whether two references are the same object, so it needs class instances
```

## These values don't support equality

```chimera in main
var e: Error = Fault.Missing
print(e == e) // error CHI0099: these values don't support equality

print((0..<3) == (0..<3)) // error CHI0099: these values don't support equality

print(print(1) == print(1)) // error CHI0099: these values don't support equality

print(add == add) // error CHI0099: these values don't support equality
```

## Classes don't support `==`

```chimera in main
print(Node(value: 1) == Node(value: 1)) // error CHI0099: classes don't support `==`
```

## A condition must be a `bool`

```chimera in main
print(3 && true) // error CHI0015: a condition must be a `bool`

print(true || 3) // error CHI0015: a condition must be a `bool`

var a := 1 ? 2 : 3 // error CHI0015: a condition must be a `bool`

if (1) // error CHI0015: a condition must be a `bool`
{ }

while ("") // error CHI0015: a condition must be a `bool`
{ }

var a := !3 // error CHI0015: a condition must be a `bool`

switch (limit)
{
    n when n => { } // error CHI0015: a condition must be a `bool`
    _ => { }
}
```

```chimera each
var flag := !1 // error CHI0015: a condition must be a `bool`
```

## This value doesn't support `toString()`

```chimera in main
print(add.toString()) // error CHI0099: this value doesn't support `toString()`

print(() => 1 < 2) // error CHI0099: this value doesn't support `toString()`

unsafe
{
    print(limit as u8*) // error CHI0099: this value doesn't support `toString()`
}

print(add) // error CHI0099: this value doesn't support `toString()`

print("{add}") // error CHI0099: this value doesn't support `toString()`
```

## This value or one of its fields doesn't support equality

```chimera in main
print([Node(value: 1)].contains(Node(value: 1))) // error CHI0099: this value or one of its fields doesn't support equality

print([Node(value: 1)] == []) // error CHI0099: this value or one of its fields doesn't support equality

assertEqual(add, add) // error CHI0099: this value or one of its fields doesn't support equality
```

## Type `…` can't be ordered

```chimera in main
var a: int? = 1
print(a == null && a > 1) // error CHI0099: type `int?` can't be ordered

var a: int? = 1
print(a != null || a > 1) // error CHI0099: type `int?` can't be ordered

print([1].sortBy(n => print(n))) // error CHI0099: type `void` can't be ordered

print([1].sortBy(n => Node(value: n))) // error CHI0099: type `Node` can't be ordered

print(Shape.Empty < Shape.Empty) // error CHI0099: type `Shape` can't be ordered

print([Node(value: 1)].sorted()) // error CHI0099: type `Node` can't be ordered

print([Shape.Empty].max()) // error CHI0099: type `Shape` can't be ordered
```

## … requires an `unsafe` block

```chimera in main
unsafe
{
    mut var n := 1
    var p := &n
    var f := () => *p // error CHI0031: reading through a pointer requires an `unsafe` block
}

print(c.stringAt(null)) // error CHI0031: calling `c.stringAt` requires an `unsafe` block

print(&total) // error CHI0031: taking an address requires an `unsafe` block

callBack(n => n, 3) // error CHI0031: calling a C function requires an `unsafe` block

unsafe
{
    print(1)
}
c.strlen(limit) // error CHI0031: calling a C function requires an `unsafe` block

var data: u8[] = [1]
print(data.pointer) // error CHI0031: `pointer` requires an `unsafe` block
print("a".cString) // error CHI0031: `cString` requires an `unsafe` block
```

```chimera each
function points(p: int*)
{
        *p = 2 // error CHI0031: writing through a pointer requires an `unsafe` block
}

var a := &limit // error CHI0031: taking an address requires an `unsafe` block

function pointers(p: int*, q: int*?)
{
    print(p + 1) // error CHI0031: pointer arithmetic requires an `unsafe` block
    print(p[0]) // error CHI0031: indexing a pointer requires an `unsafe` block
    p[0] = 1 // error CHI0031: writing through a pointer requires an `unsafe` block
    print(*p) // error CHI0031: reading through a pointer requires an `unsafe` block
    print(p as usize) // error CHI0031: converting pointers requires an `unsafe` block
    unsafe
    {
        print(*q) // error CHI0014: `q` might be `null`
        if (q != null)
        {
            print(*q)
        }
        print(p - 1) // error CHI0099: this value doesn't support `toString()`
        print(p == q)
    }
}
```

## A `…` can't be sent to another task

```chimera in main
function take(n: Node)
{ }
spawn take(Node(value: 1)) // error CHI0017: a `Node` can't be sent to another task
```

## A task can't be …, because it would outlive the function that started it

```chimera each
var a: Task<int>? = null
// error CHI0018: a task can't be stored in a top-level variable, because it would outlive the function that started it
```

```chimera
function a(): Task<int> => spawn work(1)
// error CHI0018: a task can't be returned, because it would outlive the function that started it

function main()
{ }
```

```chimera
function a(): Task<int>[] => [] // error CHI0018: a task can't be returned, because it would outlive the function that started it

function main()
{ }
```

```chimera
struct Held
{
    task: Task<int>?
}

function a(): Held => Held(task: null) // error CHI0018: a task can't be returned, because it would outlive the…

function main()
{ }
```

```chimera file second.chi
export function held(): Task<int> => spawn work2(1)
// error CHI0018: a task can't be returned, because it would outlive the function that started it

function work2(n: int): int => n
```

```chimera whole
import second

function main()
{ }
```

## `…` can't be converted to JSON

```chimera in main
print((() => 1).toJson()) // error CHI0099: `() => int` can't be converted to JSON
```

```chimera
struct Json
{
    a: Node
}

function use(): Json => Json.fromJson("") // error CHI0099: `Json` can't be converted to JSON
```

## `…` might be `null`

```chimera in main
mut var a: int? = 1
if (a == null && limit > 1)
{ }
else
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null || limit > 1)
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (limit > 1)
{
    print(1)
}
else
{
    return
}
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
switch (limit)
{
    1 when forget(mut a) => { }
    2 => print(a + 1) // error CHI0014: `a` might be `null`
    _ => { }
}

mut var a: int? = 1
if (a == null)
{
    return
}
try
{
    a = null
    risky(1)
}
catch
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a == null)
{
    return
}
try
{
    risky(1)
}
catch
{
    a = null
}
finally
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a == null)
{
    return
}
defer print(a + 1) // error CHI0014: `a` might be `null`
a = null

mut var a: int? = 1
if (a == null)
{
    return
}
for (_ in 0..<2)
{
    print(a + 1) // error CHI0014: `a` might be `null`
    a = null
}

var a := find()
do
{
    print(a.value) // error CHI0014: `a` might be `null`
}
while (a != null)

mut var s := Stamp()
if (s.node == null)
{
    return
}
s.clear()
print(s.node.value) // error CHI0014: `node` might be `null`

mut var s := Stamp()
if (s.node == null)
{
    return
}
wipe(mut s)
print(s.node.value) // error CHI0014: `node` might be `null`

mut var s := Stamp()
if (s.node != null && s.wiped())
{
    print(s.node.value) // error CHI0014: `node` might be `null`
}

mut var s := (a: Stamp(), b: 1)
if (s.a.node == null)
{
    return
}
s.a.clear()
print(s.a.node.value) // error CHI0014: `node` might be `null`

mut var s := (a: Stamp(), b: 1)
if (s.a.node == null)
{
    return
}
s.b = 2
print(s.a.node.value)
s.a = Stamp()
print(s.a.node.value) // error CHI0014: `node` might be `null`

mut var a: int? = 1
if (a != null && [forget(mut a)].length > 0)
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && "{forget(mut a)}" != "")
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && (forget(mut a), 1) == (true, 1))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && forget(mut a) is true)
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && (limit > 1 ? true : forget(mut a)))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && ((forget(mut a) ? names : names).first ?? "") == "")
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && (forget(mut a) ? names : names)[0] == "")
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && add(forget(mut a) ? 1 : 0) > 1)
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

var p: Point? = origin
print(p with { x: 1 }) // error CHI0014: `p` might be `null`

print(-maybeLimit) // error CHI0014: `maybeLimit` might be `null`

print(~maybeLimit) // error CHI0014: `maybeLimit` might be `null`

var l: int[]? = [1]
print(l[0]) // error CHI0014: `l` might be `null`

mut var l: int[]? = [1]
l[0] = 2 // error CHI0014: `l` might be `null`
l.push(1) // error CHI0014: `l` might be `null`

mut var a: int? = 1
if (a != null)
{
    a = null
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null)
{
    while (limit > 3)
    {
        print(a + 1) // error CHI0014: `a` might be `null`
        a = null
    }
}

mut var a: int? = 1
if (a != null && forget(mut a))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null)
{
    forget(mut a)
    print(a + 1) // error CHI0014: `a` might be `null`
}

var a: int? = 1
var b := a != null ? 1 : a + 1 // error CHI0014: `a` might be `null`

mut var held := Point(x: 1, label: "a")
if (held.label != null)
{
    held.label = null
    print(held.label.length) // error CHI0014: `label` might be `null`
}

var n := Node(value: 1)
if (n.next != null)
{
    print(n.next.value) // error CHI0014: `next` might be `null`
}

var a: int? = 1
if (a != null)
{
    var f := () => a + 1 // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a == null)
{
    return
}
for (i in 0..<3)
{
    print(i)
}
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
try
{
    print(1)
}
finally
{ }
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
switch (limit)
{
    1 => a = null
    2 => print(a + 1)
    _ => return
}
print(a + 1) // error CHI0014: `a` might be `null`

var a: int? = 1
switch (limit)
{
    1 when a != null => print(a + 1) // error CHI0014: `a` might be `null`
    2 => print(a + 1)
    _ => { }
}

mut var a: int? = 1
if (a == null)
{
    return
}
switch (limit)
{
    1 when forget(mut a) => print(a + 1) // error CHI0014: `a` might be `null`
    2 => print(a + 1)
    _ => { }
}

unsafe
{
    mut var a: int? = 1
    if (a != null)
    {
        var p := &a
        print(a + 1) // error CHI0014: `a` might be `null`
    }
    if (a != null && &a != null)
    {
        print(a + 1) // error CHI0014: `a` might be `null`
    }
}

if (maybeTotal != null)
{
    print(maybeTotal + 1) // error CHI0014: `maybeTotal` might be `null`
}

var s: Shape? = .Empty
if (s is null)
{
    return
}
print(s.area()) // error CHI0014: `s` might be `null`

var s: Shape? = .Empty
if (!(s is .Empty))
{
    print(s.area()) // error CHI0014: `s` might be `null`
}

mut var a: int? = 1
if (a != null && (limit > 1 ? forget(mut a) : true))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && names[forget(mut a) ? 0 : 1] == "a")
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && (origin.label?.padStart(forget(mut a) ? 1 : 0) ?? "") == "")
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && !forget(mut a))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && (forget(mut a) ? origin : origin).x > 1)
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && limit > (forget(mut a) ? 1 : 0))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var a: int? = 1
if (a != null && [forget(mut a)].contains(forget(mut a)))
{
    print(a + 1) // error CHI0014: `a` might be `null`
}

mut var l: int[]? = [1]
if (l != null)
{
    l.push(2)
    print(l.length)
    l = null
    print(l.length) // error CHI0014: `l` might be `null`
}

mut var a: int? = 1
if (a == null)
{
    return
}
var b := limit > 1 && forget(mut a)
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
var b := limit > 1 ? forget(mut a) : true
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
if (limit > 1)
{
    forget(mut a)
}
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
if (limit > 1)
{
    print(1)
}
else
{
    a = null
}
print(a + 1) // error CHI0014: `a` might be `null`

mut var a: int? = 1
if (a == null)
{
    return
}
(a, _) = (3, 4)
print(a + 1) // error CHI0014: `a` might be `null`

mut var o: Point? = null
o.x = 3 // error CHI0014: `o` might be `null`
o?.x = 3 // error CHI0014: `o` might be `null`

missing.x = 3 // error CHI0014: `missing` might be `null`

missing[0] = 3 // error CHI0014: `missing` might be `null`

var p: Point? = null
print(p.x) // error CHI0014: `p` might be `null`
print(p.total()) // error CHI0014: `p` might be `null`
print(p + 1) // error CHI0014: `p` might be `null`

var o: int[]? = null
for (i in o) // error CHI0014: `o` might be `null`
{ }

unsafe
{
    mut var n := 1
    var p: int*? = &n
    print(*p) // error CHI0014: `p` might be `null`
}

print(origin.label.length) // error CHI0014: `label` might be `null`
```

```chimera each
extension Point
{
    quarter: int => half / 2 + missing // error CHI0014: `missing` might be `null`
    static var extra: int = 5
    static made2(): int => extra + made
}

extension string
{
    shout(): string => toUpper() + trim()
    bad(): int => length + missing // error CHI0014: `missing` might be `null`
}
```
