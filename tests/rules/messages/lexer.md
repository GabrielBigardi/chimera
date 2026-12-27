# Characters and literals

What a file is made of, before anything is made of that (3).

## Block comment isn't closed

```chimera whole
function main() { }
/* never closed
// error CHI0099: block comment isn't closed
```

## A regular string can't contain a line break

```chimera whole
function main()
{
    print("one
    // error CHI0099: a regular string can't contain a line break
    two")
    // error CHI0099: a regular string can't contain a line break
}
```

```chimera whole
function main() { print('a) }
// error CHI0099: a regular string can't contain a line break
```

```chimera whole
function main() { print('a
// error CHI0099: a regular string can't contain a line break
```

```chimera whole
function main() { print("a
// error CHI0099: a regular string can't contain a line break
```

```chimera whole
function main()
{
    print('a
    // error CHI0099: a regular string can't contain a line break
```

## A literal closing brace must be escaped

```chimera whole
function main() { print("a } b") }
// error CHI0099: a literal closing brace must be escaped
```

```chimera whole
function main() { print("a) }
// error CHI0099: a literal closing brace must be escaped
```

```chimera whole
function main() { print("a {1 + 2") }
// error CHI0099: a literal closing brace must be escaped
```

## A character must contain one Unicode scalar value

```chimera whole
function main() { print('ab') }
// error CHI0099: a character must contain one Unicode scalar value
```

```chimera whole
function main() { print('') }
// error CHI0099: a character must contain one Unicode scalar value
```

## Interpolation isn't closed

```chimera whole
function main() { print("a {1
// error CHI0099: interpolation isn't closed
```

```chimera whole
function main() { print("a {print("b"
// error CHI0099: interpolation isn't closed
```

## A one-line raw string must end on its line

```chimera whole
function main()
{
    print("""one
    // error CHI0099: a one-line raw string must end on its line
        two
        """)
        // error CHI0099: a one-line raw string must end on its line
}
```

```chimera whole
function main()
{
    print(""" one
    // error CHI0099: a one-line raw string must end on its line
        """)
        // error CHI0099: a one-line raw string must end on its line
}
```

## Raw string isn't closed

```chimera whole
function main()
{
    print("""
    // error CHI0099: raw string isn't closed
        one
}
```

## Raw string content has less indentation than its closing delimiter

```chimera whole
function main()
{
    print("""
    one
    // error CHI0099: raw string content has less indentation than its closing delimiter
        """)
        // error CHI0099: a one-line raw string must end on its line
}
```

```chimera whole
function main()
{
    print("""
        one
        // error CHI0099: raw string content has less indentation than its closing delimiter
      two
        """)
        // error CHI0099: a one-line raw string must end on its line
}
```

```chimera whole
function main()
{
    print("""
    one
    """)
    print("""
        two
        // error CHI0099: raw string content has less indentation than its closing delimiter
      three
        """)
        // error CHI0099: a one-line raw string must end on its line
}
```

## Invalid Unicode escape

```chimera whole
function main() { print("\u12") }
// error CHI0099: invalid Unicode escape
```

## Invalid Unicode scalar value

```chimera whole
function main() { print("\u{12") }
// error CHI0099: invalid Unicode scalar value
```
