# Module `std.io`

Standard input, a line at a time. Writing needs no import: `print` and `printError`, which are
always available, write standard output and standard error.

## `export function readLine(): string?`

The next line from standard input, or `null` at its end.
