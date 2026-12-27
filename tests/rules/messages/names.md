# Names and imports

What a name stands for (4, 5.5).

## `…` is reserved and can't be redeclared

```chimera in main
var int := 3 // error CHI0032: `int` is reserved and can't be redeclared

for (limit in [1])
{ }
for (int in [1]) // error CHI0032: `int` is reserved and can't be redeclared
{ }
```

## Module `…` was not found

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import nowhere // error CHI0099: module `nowhere` was not found

function main()
{ }
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import std.nothing // error CHI0099: module `std.nothing` was not found

function main()
{ }
```

## Module `…` has no declaration `…`

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import { missing2 } from other // error CHI0099: module `other` has no declaration `missing2`

function main()
{ }
```

## The imported name `…` is already declared

```chimera each
var a: float = 18446744073709551615
var b := 9223372036854775807 as float
var c: f32 = 1152921573326323713
var d := 1152921573326323713 as f32
var e: float = -9007199254740995
var f := 9007199254740993 as float
// shared error CHI0032: the imported name `c` is already declared
```

```chimera
@export("p")
var a: u8*? = null

@export("q")
var b: Native = Native(a: 1, b: 2)

@export("r")
var c: int? = null // error CHI0099: `int?` isn't a C type, so C can't use the variable
// shared error CHI0032: the imported name `c` is already declared
```

```chimera each
var a: f32 = 0.0 / 0.0
var b: f32 = 1.0 / 0.0
var c := "{1.0 / 0.0} {-1.0 / 0.0} {0.0 / 0.0} {(1.0 / 0.0) as f32}"
var d := 0.0 / 0.0 < 1.0
var e := 0.0 / 0.0 >= 1.0
// shared error CHI0032: the imported name `c` is already declared

var a: i8 = 127 % -1
var b: i8 = -127 / -1
var c: i8 = -128 % 1
var d: i8 = -128 / 1
// shared error CHI0032: the imported name `c` is already declared

var a := maybeLimit == 4
var b := maybeLimit != 3
var c := Shape.Circle(radius: 1) == Shape.Empty
var d := "k" > "l"
var e := "k" <= "k"
var f := "k" >= "l"
var g := Level.Low >= Level.High
var h := limit == 3 && 1 / 0 == 1
var i := limit == 10 || 1 / 0 == 1
// shared error CHI0032: the imported name `c` is already declared

var a: i8 = 127 &+ 1
var b: i8 = -128 &- 1
var c: i8 = 64 &* 2
var d: u8 = 200 << 1
var e: i8 = -7 >> 1
var f: i8 = -128 >> 7
var g: i8 = ~5 & 0x0F | 1 ^ 3
// shared error CHI0032: the imported name `c` is already declared

var a: f32 = 0.1 + 0.2
var b: f32 = 1.0 / 3.0
var c := 0.1 as f32
var d := (0.1 as f32) as float
var e := 16777217 as f32
var f := "{0.1 as f32} {1e21} {1e-7} {100000.0} {-0.0}"
// shared error CHI0032: the imported name `c` is already declared

var a := 1e19 as int // error CHI0007: this constant expression would trap
var b := 1e19 as u64
var c := -0.5 as u8
var d := -1.5 as u8 // error CHI0007: this constant expression would trap
// shared error CHI0032: the imported name `c` is already declared

var a := maybeLimit ?? (1 / 0)
var b: float? = 3
var c := b ?? 1
var d: float? = maybeLimit // error CHI0021: `int?` can't convert automatically to `float?`
// shared error CHI0032: the imported name `c` is already declared

var a := ~5
var b := +5
var c := !true
// shared error CHI0032: the imported name `c` is already declared

var a := missing ?? "x"
var b: int? = 3
var c := b ?? 4
// shared error CHI0032: the imported name `c` is already declared

var a := (1, 2) == (1, 2)
var b := Shape.Empty == Shape.Empty
var c := "a" < "b"
var d := Level.Low < Level.High
var e := 0.1 + 0.2 != 0.3
// shared error CHI0032: the imported name `c` is already declared
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import { outside } from other // error CHI0032: the imported name `outside` is already declared

function outside(): int => 2

function main()
{
    print(outside())
}
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import { outside, outside } from other // error CHI0032: the imported name `outside` is already declared

function main()
{
    print(outside())
}
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import main // error CHI0032: the imported name `main` is already declared

function main()
{ }
```

## `…` is private to module `…`

```chimera in main
print(other.inside()) // error CHI0099: `inside` is private to module `other`

print(other.secret) // error CHI0099: `secret` is private to module `other`
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import { inside } from other // error CHI0099: `inside` is private to module `other`

function main()
{ }
```

```chimera file other.chi
export function outside(): int => 1

function inside(): int => 2
```

```chimera whole
import other

function main()
{
    print(other.inside()) // error CHI0099: `inside` is private to module `other`
}
```

## `_` is a discard, not a readable variable

```chimera in main
print(_) // error CHI0099: `_` is a discard, not a readable variable
```

## `this` is only available inside methods, properties and constructors

```chimera in main
print(this) // error CHI0099: `this` is only available inside methods, properties and constructors
```

## Name `…` isn't declared

```chimera in main
for (i in Countdown(left: 1))
{
    print(i)
}
var i := 3
print(i)
print(j) // error CHI0099: name `j` isn't declared

print(nothing) // error CHI0099: name `nothing` isn't declared

lock (nothing) // error CHI0099: name `nothing` isn't declared
{ }

function inner(): int => outer() // error CHI0099: name `outer` isn't declared
function outer(): int => inner()

var x: Missing = 3 // error CHI0099: name `Missing` isn't declared
print(x)
x.y()
```

```chimera each
function defaults(a: int = b, b: int = 1) // error CHI0099: name `b` isn't declared
{ }
```

```chimera
struct Holder
{
    item: Box<int>
    broken: Missing // error CHI0099: name `Missing` isn't declared
}

function use(h: Holder): int => h.item.value
```

```chimera each
struct Doer
{
    x: int
    double(): int => x * 2
    static run(): int
    {
        var act := double // error CHI0099: name `double` isn't declared
        return act()
    }
}
```

## `…` is private to `…`

```chimera in main
var v := Vault.make // error CHI0099: `make` is private to `Vault`
var w := Vault.key // error CHI0099: `key` is private to `Vault`

print(Vault().code) // error CHI0099: `code` is private to `Vault`

print(Vault().crack()) // error CHI0099: `crack` is private to `Vault`

print(Vault.key) // error CHI0099: `key` is private to `Vault`

Vault.key = 3 // error CHI0099: `key` is private to `Vault`

print(Vault.make()) // error CHI0099: `make` is private to `Vault`

Safe().inner = 3 // error CHI0099: `inner` is private to `Safe`

print(Vault(code: 3)) // error CHI0099: `code` is private to `Vault`

print(Vault() with { code: 2 }) // error CHI0099: `code` is private to `Vault`

print(3.halved()) // error CHI0099: `halved` is private to `int`
```

```chimera each
extension Vault
{
    steal() { key = 3 } // error CHI0099: `key` is private to `Vault`
    peek(): int => code + key // error CHI0099: `code` is private to `Vault`
}
```

## Module `…` has no member `…`

```chimera in main
print(other.missing(1)) // error CHI0099: module `other` has no member `missing`

print(fs.missing) // error CHI0099: module `std.fs` has no member `missing`

print(fs.missing()) // error CHI0099: module `std.fs` has no member `missing`
```

## This pointer needs a concrete element type

```chimera in main
unsafe
{
    var p: never* = 3 // error CHI0099: this pointer needs a concrete element type
}
```

## Tuple labels must be distinct

```chimera in main
var t: (a: int, a: int) = (1, 2) // error CHI0032: tuple labels must be distinct
```

## A type parameter takes no type arguments

```chimera each
function odd<T>(a: T<int>) // error CHI0099: a type parameter takes no type arguments
{ }
```

## Type `…` isn't declared

```chimera in main
var a: other.Missing = 3 // error CHI0099: type `other.Missing` isn't declared

var x: numbers.Missing = 3 // error CHI0099: type `numbers.Missing` isn't declared
```

## This qualified type path isn't a module member

```chimera in main
var x: limit.Missing = 3 // error CHI0099: this qualified type path isn't a module member
```

## `…` isn't a type

```chimera in main
sizeOf(missing) // error CHI0099: `missing` isn't a type

var x: limit = 3 // error CHI0099: `limit` isn't a type
```

## `…` needs … type argument…

```chimera in main
var x: Box = 3 // error CHI0099: `Box` needs 1 type argument

var x: Map<int> = [:] // error CHI0099: `Map` needs 2 type arguments
```

## `…` isn't generic

```chimera in main
var x: Point<int> = 3 // error CHI0099: `Point` isn't generic
```

## `…` doesn't implement `…`

```chimera in main
largest([Node(value: 1)]) // error CHI0099: `Node` doesn't implement `Comparable<Node>`

shown(3) // error CHI0099: `int` doesn't implement `Describable`
```

## `…` doesn't implement `Error`

```chimera in main
try
{ }
catch (e: Point) // error CHI0099: `Point` doesn't implement `Error`
{ }
```

## This value needs a concrete non-void type

```chimera in main
print([null, 1, null]) // error CHI0099: this value needs a concrete non-void type

var f := (n: void) => 1 // error CHI0099: this value needs a concrete non-void type

sizeOf(void) // error CHI0099: this value needs a concrete non-void type

apply(3, (n: int) => print(n)) // error CHI0099: this value needs a concrete non-void type

later(() => print(1), n => 1) // error CHI0099: this value needs a concrete non-void type

var m := [1: print(1)] // error CHI0099: this value needs a concrete non-void type

names[[1].map(n => // error CHI0099: this value needs a concrete non-void type
{
    return nothing2 // error CHI0099: name `nothing2` isn't declared
})[0]].x = 3

fillWith(3, print(1)) // error CHI0099: this value needs a concrete non-void type

apply(3, n => print(n)) // error CHI0099: this value needs a concrete non-void type
apply(value: 3, change: 4) // error CHI0099: the type argument `R` of `apply` can't be inferred

var n := null // error CHI0099: this value needs a concrete non-void type

var f := () => { }
var v := f() // error CHI0099: this value needs a concrete non-void type

print([1].map(n => print(n))) // error CHI0099: this value needs a concrete non-void type

var x: void = 3 // error CHI0099: this value needs a concrete non-void type

print([null]) // error CHI0099: this value needs a concrete non-void type
```

```chimera each
var a := null // error CHI0099: this value needs a concrete non-void type
```

## `…` can't be a map key or set element

```chimera in main
var m := [1.5: 1] // error CHI0099: `float` can't be a map key or set element

var m: Map<float, int> = [:] // error CHI0099: `float` can't be a map key or set element

var s: Set<Node> = [] // error CHI0099: `Node` can't be a map key or set element
```
