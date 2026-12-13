# Module `std.compress`

Compressed data in the formats the web and most tools use: gzip (`.gz` files, HTTP's `gzip`
encoding), zlib (PNG, HTTP's `deflate` encoding) and raw DEFLATE. Compressing and
decompressing let other tasks run meanwhile.

## `export enum CompressError impl Error`

A failure to decompress.

- `Invalid(reason: string)`: The data isn't in the format, is damaged, or expands past the limit.
- `message: string`

## `export function gzip(bytes: u8[]): u8[]`

`bytes` in the gzip format.

## `export function fromGzip(bytes: u8[], limit: int = 1_073_741_824): u8[] or CompressError`

The bytes that gzip data holds, at most `limit` of them (1 GiB unless given), which guards
against data that expands enormously.

## `export function zlib(bytes: u8[]): u8[]`

`bytes` in the zlib format.

## `export function fromZlib(bytes: u8[], limit: int = 1_073_741_824): u8[] or CompressError`

The bytes that zlib data holds, at most `limit` of them.

## `export function deflate(bytes: u8[]): u8[]`

`bytes` as raw DEFLATE data, without a header or checksum.

## `export function fromDeflate(bytes: u8[], limit: int = 1_073_741_824): u8[] or CompressError`

The bytes that raw DEFLATE data holds, at most `limit` of them.
