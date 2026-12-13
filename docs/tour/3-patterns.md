# 3. Patterns

## `switch`

`switch` compares a value against patterns, one arm per line. Used as an expression, every arm
gives a value; used as a statement, every arm runs code. It never falls through to the next arm.

```chimera
function describe(count: int): string => switch (count)
{
    0 => "none"
    1 => "one"
    2..=9 => "a few"
    _ => "many"
}

function main()
{
    for (count in [0, 1, 5, 40])
    {
        print("{count}: {describe(count)}")
    }
    var command := "help"
    switch (command)
    {
        "quit" or "exit" => print("bye")
        "help" =>
        {
            print("commands: quit, help")
            print("(and exit)")
        }
        _ => print("unknown command {command}")
    }
}
```

```output
0: none
1: one
5: a few
40: many
commands: quit, help
(and exit)
```

A `switch` must handle every possible value. Numbers and strings have endless values, so they
need a `_` arm; for an enum, covering every case is enough, and the compiler lists any case you
missed:

```chimera fails
enum Light
{
    Red
    Yellow
    Green
}

function action(light: Light): string => switch (light)
{
    .Red => "stop"
    .Green => "go"
}
```

```text
main.chi:8:42: error CHI0009: this `switch` doesn't handle every `Light`
  help: add an arm for `.Yellow`, or `_` for everything else
```

When you add a case to an enum later, every `switch` that forgot it stops compiling, which is
exactly where you need to look.

## Patterns

| Pattern | Matches | Example |
|---|---|---|
| `_` | anything | `_ => "other"` |
| a literal | an equal value | `0`, `"quit"`, `'a'`, `true` |
| `null` | an empty optional | `null => "nobody"` |
| a range | a number or `char` in it | `1..=9`, `'a'..='z'` |
| a name | anything, and names it | `other => "got {other}"` |
| an enum case | that case, and patterns for its data | `.Doing(progress)`, `.Box(width: 0, ..)` |
| a tuple | element by element | `(0, _)` |

`or` joins patterns in one arm, and `when` adds a condition the arm also needs:

```chimera
enum Event
{
    Key(code: int, shift: bool)
    Click(x: int, y: int)
    Resize(width: int, height: int)
    Quit
}

function handle(event: Event): string => switch (event)
{
    .Key(27, _) => "escape"
    .Key(code, shift: true) => "shifted key {code}"
    .Key(code, ..) => "key {code}"
    .Click(x, y) when x < 0 || y < 0 => "click outside"
    .Click(x, y) => "click at {x}, {y}"
    .Resize(..) or .Quit => "window event"
}

function main()
{
    var events: Event[] = [
        .Key(27, false),
        .Key(65, true),
        .Key(66, false),
        .Click(-1, 4),
        .Click(3, 4),
        .Quit,
    ]
    for (event in events)
    {
        print(handle(event))
    }
}
```

```output
escape
shifted key 65
key 66
click outside
click at 3, 4
window event
```

Data inside a case is matched by position, or by label (`shift: true`); `..` at the end ignores
the fields you didn't write. Arms are tried in order, and an arm that can never match, such as
one after `_`, is an error.

## Optionals and tuples

A `switch` on an optional matches `null` for the empty case, and other patterns see the value
inside, so `other` below is a `string`:

```chimera
function greet(name: string?): string => switch (name)
{
    null => "Hello, stranger."
    "" => "Hello, whoever you are."
    other => "Hello, {other}."
}

function main()
{
    print(greet(null))
    print(greet("Ada"))
}
```

```output
Hello, stranger.
Hello, Ada.
```

Matching a tuple decides on several values at once:

```chimera
function fizzBuzz(number: int): string => switch ((number % 3, number % 5))
{
    (0, 0) => "FizzBuzz"
    (0, _) => "Fizz"
    (_, 0) => "Buzz"
    _ => "{number}"
}

function main()
{
    for (number in 9..=15)
    {
        print(fizzBuzz(number))
    }
}
```

```output
Fizz
Buzz
11
Fizz
13
14
FizzBuzz
```

## `is`

`value is pattern` tests one pattern and gives a `bool`. Names the pattern binds can be used where
the test is known to be true:

```chimera
enum Job
{
    Waiting
    Running(percent: int)
    Finished
}

function main()
{
    var job: Job = .Running(80)
    if (job is .Running(percent) && percent > 50)
    {
        print("more than halfway: {percent}%")
    }
    print(job is .Finished)
}
```

```output
more than halfway: 80%
false
```

Next: [Functions, interfaces and generics](4-functions.md).
