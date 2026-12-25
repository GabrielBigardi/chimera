# Module `std.io`

Standard input, by lines or bytes. Writing needs no import: `print` and `printError`, which are
always available, write standard output and standard error.

## `export function readLine(): string?`

The next line from standard input, or `null` at its end.

## `export function readBytes(count: int): u8[]`

The next `count` bytes from standard input, waiting for all of them, or fewer when it ends first.
