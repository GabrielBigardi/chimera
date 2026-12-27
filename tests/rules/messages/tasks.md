# Tasks

What a task gives and where it can be (17.2, 17.3).

## A lambda can't capture task `…`, because the task could outlive the function that started it

```chimera
test "waits"
{
    var t := spawn work(1)
    print(await t)
}

test "holds"
{
    var t := spawn work(1)
    var f := () => await t
    // error CHI0018: a lambda can't capture task `t`, because the task could outlive the function that started it
    print(f())
}

function main()
{ }
```

```chimera
function use()
{
    var task := spawn work(1)
    var f := () => await task
    // error CHI0018: a lambda can't capture task `task`, because the task could outlive the function that started it
    print(f())
}

function main()
{ }
```

```chimera
function use()
{
    var task := spawn work(1)
    function inner(): int => await task // error CHI0018: a lambda can't capture task `task`, because the task…
    print(inner())
}

function main()
{ }
```
