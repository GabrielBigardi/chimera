# Pointers

What can go wrong with memory is only in `unsafe` blocks (19.2).

## Outside `unsafe`

Taking an address, a list's or an array's elements as a pointer, and calling C aren't allowed.

```chimera shared
function main()
{
    ...
}
```

```chimera each
mut var x := 1
var p := &x // error CHI0031: taking an address requires an `unsafe` block

var values: i32[2] = .filled(0)
print(values.pointer) // error CHI0031: `pointer` requires an `unsafe` block
```

```chimera
@extern("C")
function abs(value: i32): i32

function main()
{
    print(abs(-1)) // error CHI0031: calling a C function requires an `unsafe` block
}
```

## An address counts as a use

Whoever has a variable's address can read it, and writing through a pointer reads the pointer.

```chimera shared
class C
{
    mut count: int = 0
}

function show(p: int*)
{
    unsafe
    {
        print(*p)
    }
}

function main()
{
    unsafe
    {
        ...
    }
}
```

```chimera each
var x := 1
show(&x)

var x := (left: 1, right: 2)
show(&x.right)

var x := [1, 2]
show(&x[1])

var x := C()
show(&x.count)

mut var target := 0
var x := &target
x[0] = 1
show(&target)

mut var target := 0
var x := &target
*x = 1
show(&target)

var x := 1 // warning CHI0302: variable `x` isn't used
```
