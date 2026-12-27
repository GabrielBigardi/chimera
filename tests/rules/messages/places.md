# Places

What can be changed, and through what (5.3, 10.2).

## This expression isn't an assignable place

```chimera in main
(() => origin)().x = 3 // error CHI0099: this expression isn't an assignable place

add(1).x = 3 // error CHI0099: this expression isn't an assignable place
origin.total().x = 3 // error CHI0099: this expression isn't an assignable place

add(1).x = 3 // error CHI0099: this expression isn't an assignable place

origin.total() = 3 // error CHI0099: this expression isn't an assignable place

limit.x = 3 // error CHI0099: this expression isn't an assignable place

greeting[0] = 'a' // error CHI0099: this expression isn't an assignable place

3 = 4 // error CHI0099: this expression isn't an assignable place

add(1) = 3 // error CHI0099: this expression isn't an assignable place

(1, 2) = (3, 4) // error CHI0099: this expression isn't an assignable place

Point(x: 1).move(2) // error CHI0099: this expression isn't an assignable place

unsafe
{
    print(&3) // error CHI0099: this expression isn't an assignable place
}

print([1, 2].push(3)) // error CHI0099: this expression isn't an assignable place

"abc".chars().push('d') // error CHI0099: this expression isn't an assignable place

Point.origin().move(1) // error CHI0099: this expression isn't an assignable place

mut var n := 1
swap(mut(n), mut 3) // error CHI0099: this expression isn't an assignable place

bump(mut Point.origin()) // error CHI0099: this expression isn't an assignable place

bump(mut[Point(x: 1)][0]) // error CHI0099: this expression isn't an assignable place

(limit > 0 ? Point(x: 1) : Point(x: 2)).move(1) // error CHI0099: this expression isn't an assignable place

var text := "a"
text.x += 1 // error CHI0099: this expression isn't an assignable place
```

## Only pointers can be dereferenced

```chimera in main
unsafe
{
    print(*limit) // error CHI0099: only pointers can be dereferenced
    *limit = 3 // error CHI0099: only pointers can be dereferenced
}
```

## Field `…` can't be changed because it isn't declared `mut`

```chimera in main
var n := Node(value: 1)
n.value = 2 // error CHI0002: field `value` can't be changed because it isn't declared `mut`
```

```chimera each
class Early
{
    a: int
    constructor(n: int)
    {
        if (n > 1) { a = 1 } else // error CHI0002: field `a` can't be changed because it isn't declared `mut`
        {
            a = 2 // error CHI0002: field `a` can't be changed because it isn't declared `mut`
        }
        return 3 // error CHI0099: a constructor returns the value it builds
    }
}
```

## `…` can't be changed because it was declared with `var`

```chimera in main
byKey.remove("one") // error CHI0003: `byKey` can't be changed because it was declared with `var`

var s: Set<int> = [1]
s.add(2) // error CHI0003: `s` can't be changed because it was declared with `var`

byKey["a"] += 1 // error CHI0002: `byKey` can't be changed because it was declared with `var`

other.open = 3 // error CHI0002: `open` can't be changed because it was declared with `var`

var o: Point? = null
o?.move(1) // error CHI0003: `o` can't be changed because it was declared with `var`

byKey["a"] = 3 // error CHI0002: `byKey` can't be changed because it was declared with `var`

limit = 3 // error CHI0002: `limit` can't be changed because it was declared with `var`

var a := 1
a = 2 // error CHI0002: `a` can't be changed because it was declared with `var`

var a := [1]
a.push(2) // error CHI0003: `a` can't be changed because it was declared with `var`
a[0] = 3 // error CHI0002: `a` can't be changed because it was declared with `var`

origin.x = 3 // error CHI0002: `origin` can't be changed because it was declared with `var`

for (i in 0..<3)
{
    i = 2 // error CHI0002: `i` can't be changed because it was declared with `var`
}

var p: Point? = Point(x: 1)
if (p != null)
{
    p.move(1) // error CHI0003: `p` can't be changed because it was declared with `var`
}

function change(mut n: int)
{
    n += 1
}
change(mut limit) // error CHI0002: `limit` can't be changed because it was declared with `var`
```

## `this` can't be changed because the method isn't `mut`

```chimera each
struct Still
{
    x: int
    step() { x = 3 } // error CHI0002: `this` can't be changed because the method isn't `mut`
    step2() { this.x += 1 } // error CHI0002: `this` can't be changed because the method isn't `mut`
    mut step3() { step()
        x += 1 }
    step4() { step3() } // error CHI0003: `this` can't be changed because the method isn't `mut`
    step5(): () => int => () => x
    mut step6()
    {
        var f := () =>
        {
            x = 2 // error CHI0002: `this` is a captured copy and can't be changed
        }
    }
}
```

## `…` is a captured copy and can't be changed

```chimera in main
mut var a := 1
var f := () =>
{
    a = 2 // error CHI0002: `a` is a captured copy and can't be changed
}
```

## `…` can't be changed because parameters are immutable

```chimera in main
[Point(x: 1)].map(p => p.move(2)) // error CHI0003: `p` can't be changed because parameters are immutable
```

```chimera each
function change(n: int, p: Point, l: int[])
{
    n = 3 // error CHI0002: `n` can't be changed because parameters are immutable
    p.move(1) // error CHI0003: `p` can't be changed because parameters are immutable
    p.x = 2 // error CHI0002: `p` can't be changed because parameters are immutable
    l.push(1) // error CHI0003: `l` can't be changed because parameters are immutable
    l[0] = 2 // error CHI0002: `l` can't be changed because parameters are immutable
}
```
