# Module `std.encoding`

Bytes written as text, in hexadecimal or base64, and read back.

## `export function hex(bytes: u8[]): string`

Two lowercase hexadecimal digits a byte, as digests are usually shown.

## `export function fromHex(text: string): u8[]?`

The bytes that hexadecimal text, in either case, writes; `null` when it isn't an even number
of hexadecimal digits.

## `export function base64(bytes: u8[]): string`

Base64 with `+`, `/` and `=` padding (RFC 4648), as email and data URLs use.

## `export function base64Url(bytes: u8[]): string`

URL-safe base64 with `-` and `_` and no padding, as tokens such as JWTs use.

## `export function fromBase64(text: string): u8[]?`

The bytes base64 text writes, in either alphabet, with or without padding, skipping spaces and
line breaks; `null` when it isn't base64.
