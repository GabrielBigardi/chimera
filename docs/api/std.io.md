# Module `std.io`

Standard input, by lines or bytes, and standard output, by any text or bytes. Whole lines need no
import: `print` and `printError`, which are always available, write them.

## `export function readLine(): string?`

The next line from standard input, or `null` at its end.

## `export function readBytes(count: int): u8[]`

The next `count` bytes from standard input, waiting for all of them, or fewer when it ends first.

## `export function write(text: string)`

Writes text to standard output as it is, without a line break after it.

## `export function writeBytes(bytes: u8[])`

Writes bytes to standard output, such as those of a picture that another program reads.
