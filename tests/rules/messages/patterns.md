# Patterns

`switch` and `is` (9).

## This switch arm can never match

```chimera in main
var o: int? = 1
switch (o)
{
    n => { }
    1 => { } // error CHI0010: this switch arm can never match
    null => { }
}

switch (limit)
{
    _ => { }
    1 => { } // error CHI0010: this switch arm can never match
}

switch (limit)
{
    1 => { }
    1 => { } // error CHI0010: this switch arm can never match
    _ => { }
}

var o: int? = 1
switch (o)
{
    n => { }
    m => { } // error CHI0010: this switch arm can never match
    null => { }
}
```

## Alternative patterns must bind the same names and types

```chimera in main
var s: Shape = .Empty
switch (s)
{
    .Circle(a) or .Square(b, _) => { } // error CHI0099: alternative patterns must bind the same names and types
    _ => { }
}

var s: Shape = .Empty
switch (s)
{
    .Circle(a) or .Empty => { } // error CHI0099: alternative patterns must bind the same names and types
    _ => { }
}
```

## A switch needs an arm

```chimera in main
switch (limit)
{ }
// shared error CHI0009: a switch needs an arm
```

## This `switch` doesn't handle every `…`

```chimera in main
switch (limit > 1) // error CHI0009: this `switch` doesn't handle every `bool`
{
    false => { }
}

var o: Shape? = .Empty
switch (o) // error CHI0009: this `switch` doesn't handle every `Shape?`
{
    .Circle(_) => { }
    .Square(..) => { }
    .Group(..) => { }
    .Empty => { }
}

var o: int? = 1
switch (o) // error CHI0009: this `switch` doesn't handle every `int?`
{
    null => { }
    1 => { }
}

switch (limit) // error CHI0009: this `switch` doesn't handle every `int`
{
    1 => { }
}

var s: Shape = .Empty
switch (s) // error CHI0009: this `switch` doesn't handle every `Shape`
{
    .Circle(r) => { }
    .Empty => { }
}

switch (limit > 1) // error CHI0009: this `switch` doesn't handle every `bool`
{
    true => { }
}

var o: Shape? = null
var v := switch (o) // error CHI0009: this `switch` doesn't handle every `Shape?`
{
    .Empty => 1
    null => 2
}
```

## A pattern binds this name more than once

```chimera in main
var s: Shape = .Empty
switch (s)
{
    .Square(a, a) => { } // error CHI0030: a pattern binds this name more than once
    _ => { }
}
```

## Alternative patterns bind incompatible types

```chimera in main
var s: Shape = .Empty
switch (s)
{
    .Circle(a) or .Square(a, _) => { } // error CHI0099: alternative patterns bind incompatible types
    _ => { }
}
```

## Null can't match a non-optional value

```chimera in main
switch (limit)
{
    null => { } // error CHI0010: null can't match a non-optional value
    _ => { }
}
```

## Range patterns need numbers or characters

```chimera in main
switch ("a")
{
    1..<2 => { } // error CHI0099: range patterns need numbers or characters
    _ => { }
}
```

## This tuple pattern doesn't match the value's type

```chimera in main
switch ((1, 2))
{
    (1, 2, 3) => { } // error CHI0099: this tuple pattern doesn't match the value's type
    _ => { }
}
```

## An enum case pattern needs an enum subject

```chimera in main
switch (origin)
{
    .Circle(r) => { } // error CHI0099: an enum case pattern needs an enum subject
    _ => { }
}
```

## This enum case belongs to a different type

```chimera in main
var s: Shape = .Empty
switch (s)
{
    Level.Low => { } // error CHI0099: this enum case belongs to a different type
    _ => { }
}
```

## Enum `…` has no case `…`

```chimera in main
print(Shape.Missing) // error CHI0099: enum `Shape` has no case `Missing`

var s: Shape = .Missing // error CHI0099: enum `Shape` has no case `Missing`
```

## Enum case pattern has the wrong number of fields

```chimera in main
var s: Shape = .Empty
switch (s)
{
    .Circle(a, b) => { } // error CHI0099: enum case pattern has the wrong number of fields
    _ => { }
}
```

## Enum pattern field names must match and be unique

```chimera in main
var s: Shape = .Empty
switch (s)
{
    .Square(side: a, side: b) => { } // error CHI0099: enum pattern field names must match and be unique
    _ => { }
}

var s: Shape = .Empty
switch (s)
{
    .Square(size: a, name: b) => { } // error CHI0099: enum pattern field names must match and be unique
    _ => { }
}
```
