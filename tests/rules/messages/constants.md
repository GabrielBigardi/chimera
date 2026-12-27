# Constants

What is worked out while compiling (4.5).

## A top-level initializer must be a compile-time constant; calls and mutable variables aren't allowed

```chimera each
var a := origin with { x: 3 }
// error CHI0007: a top-level initializer must be a compile-time constant; calls and mutable variables aren't allowed

var a := limit is 10 // error CHI0007: a top-level initializer must be a compile-time…

var a := () => 3 // error CHI0007: a top-level initializer must be a compile-time…

var a := stop // error CHI0007: a top-level initializer must be a compile-time…

@inline
function square(x: int): int => x * x
mut var changing := 3
var fixedOne := changing // error CHI0007: a top-level initializer must be a compile-time…
var negative := -changing // error CHI0007: a top-level initializer must be a compile-time…

var a := add(1) // error CHI0007: a top-level initializer must be a compile-time…

var a := total // error CHI0007: a top-level initializer must be a compile-time…

var a := [1, 2][0] // error CHI0007: a top-level initializer must be a compile-time…

var a := Node(value: 1) // error CHI0007: a top-level initializer must be a compile-time…

var a := origin.x // error CHI0007: a top-level initializer must be a compile-time…
```

```chimera
struct Fine
{
    a: int
    constructor(a: int, b: int = a)
    {
        this.a = a + b
        if (a == 0) { return }
        if (b == 0) { panic("") }
    }
}

var f := Fine(1) // error CHI0007: a top-level initializer must be a compile-time…
```

## This constant expression would trap

```chimera each
var a: i8 = -128 % -1 // error CHI0007: this constant expression would trap

var a: u64 = 18446744073709551615 + 1 // error CHI0007: this constant expression would trap

var a: u64 = 18446744073709551615 * 2 // error CHI0007: this constant expression would trap

var a: u64 = 3 - 4 // error CHI0007: this constant expression would trap

var a: i64 = -9223372036854775807 - 1
var b := a - 1 // error CHI0007: this constant expression would trap

var a := 1e39 as f32 // error CHI0007: this constant expression would trap

var a := -1 as u8 // error CHI0007: this constant expression would trap

var a := limit as u8 + 250 // error CHI0007: this constant expression would trap

var a := [1, 2] as float[] // error CHI0007: this constant expression would trap

var a: Describable = origin // error CHI0007: this constant expression would trap

var a: Error = Fault.Missing // error CHI0007: this constant expression would trap

var a := true ? 1 : 1 / 0
var b := false ? 1 : 1 / 0 // error CHI0007: this constant expression would trap

var a: int = 1 / 0 // error CHI0007: this constant expression would trap

var a := 9223372036854775807 + 1 // error CHI0007: this constant expression would trap

var a: u8 = 250 + 10 // error CHI0007: this constant expression would trap

var a := 1 << 64 // error CHI0007: this constant expression would trap

var a := -9223372036854775807 - 2 // error CHI0007: this constant expression would trap

var a: i8 = -128 / -1 // error CHI0007: this constant expression would trap

var a := (1e30 as int) // error CHI0007: this constant expression would trap

var a := 5 % 0 // error CHI0007: this constant expression would trap

var a := (1.5 as int, 300 as u8) // error CHI0007: this constant expression would trap

var a := limit == 10 && 1 / 0 == 1 // error CHI0007: this constant expression would trap
```

## `…` calls the `compareTo` of `…`, so this isn't a constant

```chimera
struct Ranked impl Comparable<Ranked>
{
    rank: int
    compareTo(other: Ranked): int => rank - other.rank
}

var isLess := Ranked(rank: 1) < Ranked(rank: 2) // error CHI0007: `<` calls the `compareTo` of `Ranked`, so this isn't a constant
```

## This expression isn't a supported compile-time constant

```chimera each
var a := 0..<3 // error CHI0007: this expression isn't a supported compile-time constant
```
