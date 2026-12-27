# Declarations

Types and their members (11 to 14).

## The name `…` is declared more than once

```chimera each
function main<T>()
{ }
// shared error CHI0008: the name `main` is declared more than once
```

## `@…` can't be applied here

```chimera each
@inline // error CHI0099: `@inline` can't be applied here
var shown: i32 = 1
```

## `@export` needs a C symbol name

```chimera each
@export("two words") // error CHI0099: `@export` needs a C symbol name
var shown: i32 = 1
```

## A variable has one C name

```chimera each
@export("a")
@export("b") // error CHI0099: a variable has one C name
var shown: i32 = 1
```

## Type parameter `…` is declared twice

```chimera each
struct Twice<T, T> // error CHI0032: type parameter `T` is declared twice
{
    value: T
}
```

## `…` isn't an interface

```chimera each
function use<T impl Point>(value: T) // error CHI0099: `Point` isn't an interface
{ }

struct Odd impl Point // error CHI0099: `Point` isn't an interface
{ }
```

## `@…` can't be applied to this declaration

```chimera each
@layout("C") // error CHI0099: `@layout` can't be applied to this declaration
enum Sized
{
    One
}
```

## `@…` isn't a struct attribute

```chimera each
@inline // error CHI0099: `@inline` isn't a struct attribute
struct Small
{
    x: int
}
```

## `@…` has invalid arguments

```chimera each
@layout // error CHI0099: `@layout` has invalid arguments
struct Laid
{
    x: i32
}

@layout("D") // error CHI0099: `@layout` has invalid arguments
struct Laid
{
    x: i32
}

@align(3) // error CHI0099: `@align` has invalid arguments
struct Laid
{
    x: i32
}
```

## A weak field must have an optional class type

```chimera each
class Loose
{
    weak mut other: Point? = null // error CHI0099: a weak field must have an optional class type
}

class Loose
{
    weak mut other: Node = Node(value: 1) // error CHI0099: a weak field must have an optional class type
}
```

## A struct has duplicate field names

```chimera each
struct Pair // error CHI0032: a struct has duplicate field names
{
    a: int
    a: string
}
```

## An enum's raw type must be an integer type

```chimera each
enum Named: string // error CHI0099: an enum's raw type must be an integer type
{
    One = 1
}
```

## Enum case `…` is declared twice

```chimera each
enum Color2
{
    Red
    Red // error CHI0032: enum case `Red` is declared twice
}
```

## An enum case has duplicate field names

```chimera each
enum Event2
{
    Move(x: int, x: int) // error CHI0032: an enum case has duplicate field names
}
```

## This enum has no raw type

```chimera each
enum Plain2
{
    One = 1 // error CHI0099: this enum has no raw type
}
```

## An enum with raw values can't have associated data

```chimera each
enum Coded2: int
{
    One(value: int) = 1 // error CHI0099: an enum with raw values can't have associated data
}
```

## The raw value of `…`, …, doesn't fit `…`

```chimera each
enum Wide: u64
{
    A = 18446744073709551615
    B // error CHI0099: the raw value of `B`, 18446744073709551616, doesn't fit `u64`
}

enum Coded: u8
{
    A = 255
    B // error CHI0099: the raw value of `B`, 256, doesn't fit `u8`
}
```

## Two enum cases share a raw value

```chimera each
enum Coded: int
{
    A = 1 + 2
    B = 3 // error CHI0032: two enum cases share a raw value
}
```

## An enum needs at least one case

```chimera each
enum None2 // error CHI0099: an enum needs at least one case
{ }
```

## `…` is generated automatically

```chimera each
struct Same impl Equatable // error CHI0099: `Equatable` is generated automatically
{
    x: int
}
```

## This interface is listed twice

```chimera each
struct Shown2 impl Describable, Describable // error CHI0032: this interface is listed twice
{
    size: int
    describe(): string => ""
}
```

## `…` is already declared in this type

```chimera each
struct Twins
{
    x: int
    static var x: int = 1 // error CHI0032: `x` is already declared in this type
}

struct Twins
{
    static var made: int = 1
    static var made: int = 2 // error CHI0032: `made` is already declared in this type
}

class Twins
{
    go(): int => 1
    static var go: int = 1 // error CHI0032: `go` is already declared in this type
}
```

## A generic type can't declare static variables

```chimera each
struct Counted<T>
{
    value: T
    static mut var made: int = 0 // error CHI0099: a generic type can't declare static variables
}
```

## `@…` can't be applied to a static variable

```chimera each
struct Point2
{
    x: int
    @export("made") // error CHI0099: `@export` can't be applied to a static variable
    static var made: int = 0
}
```

## Only structs and classes declare a constructor

```chimera each
enum Color2
{
    Red
    constructor() { } // error CHI0099: only structs and classes declare a constructor
}
```

## A type may declare one constructor

```chimera each
struct Many
{
    x: int
    constructor() { x = 1 }
    constructor(y: int) { x = y } // error CHI0032: a type may declare one constructor
}
```

## Only classes declare a destructor

```chimera each
struct Open
{
    x: int
    destructor() { } // error CHI0099: only classes declare a destructor
}
```

## A class may declare one destructor

```chimera each
class Open
{
    destructor() { }
    destructor() { } // error CHI0032: a class may declare one destructor
}
```

## `…` is already declared for this type

```chimera each
struct Pair
{
    a: int
    a(): int => 1 // error CHI0032: `a` is already declared for this type
}

struct Pair
{
    value(): int => 1
    value(): int => 2 // error CHI0032: `value` is already declared for this type
}

extension Point
{
    total(): int => 1 // error CHI0032: `total` is already declared for this type
}

extension int
{
    again(): int => 1
    again(): int => 2 // error CHI0032: `again` is already declared for this type
}
```

```chimera
struct Whole2
{
    toString(): string => "a"
}

extension Whole2
{
    toString(): string => "b" // error CHI0032: `toString` is already declared for this type
}
```

## This type can't be extended

```chimera each
extension Describable // error CHI0099: this type can't be extended
{
    twice2(): int => 1
}

extension void // error CHI0099: this type can't be extended
{
    nothing(): int => 1
}
```

## Extensions of generic instances aren't supported

```chimera each
extension Box<int> // error CHI0099: extensions of generic instances aren't supported
{
    first2(): int => value
}
```

## `…` is already declared in this extension

```chimera each
extension int
{
    static var many: int = 1
    static var many: int = 2 // error CHI0032: `many` is already declared in this extension
}

extension int
{
    many(): int => 1
    static var many: int = 2 // error CHI0032: `many` is already declared in this extension
}
```
