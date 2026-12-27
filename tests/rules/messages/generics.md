# Copies of generic code

What only shows in them (15).

## Generic instantiation doesn't terminate

```chimera
function grow<T>(value: T, times: int): int // error CHI0099: generic instantiation doesn't terminate
{
    if (times == 0)
    {
        return 0
    }
    return grow([value], times - 1) + 1
}

function use()
{
    print(grow(1, 3))
}
```

```chimera
function left<T>(value: T, n: int): int => n == 0 ? 1 : right((value, 1), n - 1)

function right<T>(value: T, n: int): int => n == 0 ? 1 : left([value], n - 1)
// error CHI0099: generic instantiation doesn't terminate

function use()
{
    print(left(1, 3))
}
```

```chimera file deep.chi
export function grow<T>(value: T, times: int): int => times == 0 ? 0 : grow([value], times - 1) + 1
// error CHI0099: generic instantiation doesn't terminate
```

```chimera whole
import { grow } from deep

function main()
{
    print(grow(1, 3))
}
```
