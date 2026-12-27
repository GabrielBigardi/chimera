# Warnings

They don't stop a program from being built.

## Names and variables

Names follow a convention (3.4), and a variable is there to be used.

```chimera shared
function main()
{
    ...
}
```

```chimera each
var Unused := 1 // warning CHI0300: name `Unused` breaks Chimera's naming convention
// warning CHI0302: variable `Unused` isn't used
```

```chimera
class C
{
    mut x: int = 0
}

function main()
{
    var c := C()
    c.x = 1
}
```

An argument can be looked at more than once, to infer a type and then as that type. Its warning is given once.

```chimera
struct Box<T>
{
    value: T
}

function main()
{
    var box := Box(value: [1].map(n => 3)) // warning CHI0302: variable `n` isn't used
    print(box.value)
}
```
