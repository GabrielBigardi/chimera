# Module `std.c`

C's types and standard library, for calling C code. Everything here runs inside `unsafe`, since
the compiler can't check what happens to memory on the C side.

The types are C's, with the sizes C gives them on the system a program is built for:
`c.char` (`u8`, as `text.cString` points at), `c.schar`, `c.uchar`, `c.short`, `c.ushort`,
`c.int` and `c.uint` (32 bits), `c.long` and `c.ulong` (32 bits on Windows, 64 bits on Linux and
macOS), `c.longlong`, `c.ulonglong`, `c.size`, `c.ssize`, `c.intptr`, `c.uintptr`, `c.float`
(`f32`), `c.double` (`f64`), `c.bool`, and `c.wchar` (`wchar_t`: 16 bits on Windows, 32 bits
elsewhere). Each is the Chimera type of that size, so a `c.long` is an `i32` in a Windows
build and an `i64` in a Linux build.

In 32-bit WebAssembly (`wasi-wasm`), `c.long`, `c.ulong`, `c.size`, `c.ssize`, `c.intptr` and
`c.uintptr` are 32 bits. C's `void*` is `u8*` here, and a pointer that may be null is `u8*?`.

## `export function bytesAt(pointer: u8*, count: size): u8[]`

A copy of the `count` bytes at `pointer`.

## `export function stringAt(pointer: u8*?): string?`

The text of the NUL-terminated C string at `pointer`, or `null` when `pointer` is null or the
bytes aren't valid UTF-8.

## `export function stringAtLossy(pointer: u8*?): string`

The text of the NUL-terminated C string at `pointer`, with U+FFFD in place of each byte that
isn't valid UTF-8; `""` when `pointer` is null.

## `export function strlen(text: u8*): size`

The number of bytes before the string's NUL.

## `export function strcmp(left: u8*, right: u8*): i32`

Compares two strings byte by byte: negative, zero or positive.

## `export function strncmp(left: u8*, right: u8*, count: size): i32`

Compares at most `count` bytes of two strings.

## `export function strchr(text: u8*, character: i32): u8*?`

The first `character` in the string, or `null`.

## `export function strrchr(text: u8*, character: i32): u8*?`

The last `character` in the string, or `null`.

## `export function strstr(text: u8*, needle: u8*): u8*?`

Where `needle` first appears in `text`, or `null`.

## `export function memcpy(target: u8*, source: u8*, count: size): u8*`

Copies `count` bytes to `target`, which mustn't overlap `source`; gives `target`.

## `export function memmove(target: u8*, source: u8*, count: size): u8*`

Copies `count` bytes to `target`, which may overlap `source`; gives `target`.

## `export function memset(target: u8*, value: i32, count: size): u8*`

Sets `count` bytes at `target` to `value`; gives `target`.

## `export function memcmp(left: u8*, right: u8*, count: size): i32`

Compares `count` bytes: negative, zero or positive.

## `export function memchr(bytes: u8*, value: i32, count: size): u8*?`

The first byte equal to `value` among `count` bytes, or `null`.

## `export function malloc(bytes: size): u8*?`

`bytes` bytes of uninitialized memory, or `null` when there isn't enough. Give it back with `free`.

## `export function calloc(count: size, bytes: size): u8*?`

Memory for `count` items of `bytes` bytes each, set to zero, or `null`.

## `export function realloc(memory: u8*?, bytes: size): u8*?`

Memory moved or grown to `bytes` bytes, keeping its contents, or `null`.

## `export function free(memory: u8*?)`

Gives back memory from `malloc`, `calloc` or `realloc`.

## `export function abs(value: i32): i32`

The absolute value of a C `int`.

## `export function labs(value: long): long`

The absolute value of a C `long`.

## `export function llabs(value: i64): i64`

The absolute value of a C `long long`.

## `export function atoi(text: u8*): i32`

The number at the start of a string, or 0.

## `export function strtol(text: u8*, end: u8**?, base: i32): long`

The number at the start of a string, in `base`; `end`, when given, receives where it stopped.

## `export function strtoul(text: u8*, end: u8**?, base: i32): ulong`

Like `strtol`, for a C `unsigned long`.

## `export function strtoll(text: u8*, end: u8**?, base: i32): i64`

Like `strtol`, for a C `long long`.

## `export function strtoull(text: u8*, end: u8**?, base: i32): u64`

Like `strtol`, for a C `unsigned long long`.

## `export function strtod(text: u8*, end: u8**?): f64`

The floating-point number at the start of a string.

## `export function getenv(name: u8*): u8*?`

The value of an environment variable, or `null`. Use `c.stringAt` to read it.

## `export function system(command: u8*): i32`

Runs a command with the system's shell and gives its status.

## `export function abort()`

Ends the program at once, without running exit handlers.

## `export function isalpha(character: i32): i32`

Whether the byte is an ASCII letter.

## `export function isdigit(character: i32): i32`

Whether the byte is an ASCII digit.

## `export function isalnum(character: i32): i32`

Whether the byte is an ASCII letter or digit.

## `export function isspace(character: i32): i32`

Whether the byte is a space, tab, newline, vertical tab, form feed or carriage return.

## `export function isupper(character: i32): i32`

Whether the byte is an uppercase ASCII letter.

## `export function islower(character: i32): i32`

Whether the byte is a lowercase ASCII letter.

## `export function isxdigit(character: i32): i32`

Whether the byte is a hexadecimal digit.

## `export function toupper(character: i32): i32`

The uppercase form of an ASCII letter; other bytes stay as they are.

## `export function tolower(character: i32): i32`

The lowercase form of an ASCII letter; other bytes stay as they are.

## `export function puts(text: u8*): i32`

Writes a string and a newline to standard output.

## `export function putchar(character: i32): i32`

Writes one byte to standard output.
