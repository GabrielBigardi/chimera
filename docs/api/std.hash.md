# Module `std.hash`

Message digests and checksums of bytes. Hash text through its UTF-8 bytes, as in
`hash.sha256(text.bytes())`, and show a digest with `encoding.hex`.

## `export enum Algorithm`

The digests that `digest` and `hmac` compute.

- `Md5`
- `Sha1`
- `Sha256`
- `Sha512`

## `export function digest(algorithm: Algorithm, bytes: u8[]): u8[]`

The digest of `bytes`: 16 bytes for MD5, 20 for SHA-1, 32 for SHA-256 and 64 for SHA-512.
MD5 and SHA-1 are broken for security and fit only checksums and old formats.

## `export function md5(bytes: u8[]): u8[]`

## `export function sha1(bytes: u8[]): u8[]`

## `export function sha256(bytes: u8[]): u8[]`

## `export function sha512(bytes: u8[]): u8[]`

## `export function crc32(bytes: u8[]): int`

The CRC-32 checksum that zip, gzip and PNG use, from 0 to 2^32 - 1.

## `export function fnv1a(bytes: u8[]): int`

The 64-bit FNV-1a hash: fast and well spread for hash tables, but not for security.

## `export function hmac(algorithm: Algorithm, key: u8[], message: u8[]): u8[]`

The HMAC of `message` with a secret `key` (RFC 2104), which proves a message came from someone
who knows the key. Check one with `equal`.

## `export function equal(left: u8[], right: u8[]): bool`

Whether two digests are the same, in a time that doesn't depend on where they differ, so
checking a secret HMAC this way doesn't leak it.
