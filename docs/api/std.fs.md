# Module `std.fs`

Files and directories: reading and writing whole files as text or bytes, `File` for reading
and writing a part at a time, listing, creating and removing directories, and copying,
renaming and measuring files. Paths are text; `std.path` builds and takes them apart.

## `export enum IoError impl Error`

Failures of file-system operations.

- `NotFound(path: string)`
- `PermissionDenied(path: string)`
- `AlreadyExists(path: string)`
- `Failed(path: string, reason: string)`
- `message: string`: What went wrong, for people.

## `export enum FileMode`

How `open` opens a file.

- `Read`
- `Write`
- `Append`

## `export function read(path: string): string or IoError`

Reads a whole UTF-8 text file. A file that isn't UTF-8 is an error; read it with `readBytes`.

## `export function write(path: string, text: string): void or IoError`

Replaces the file's contents with `text`, creating the file if needed.

## `export function append(path: string, text: string): void or IoError`

Adds `text` to the end of the file, creating the file if needed.

## `export function readBytes(path: string): u8[] or IoError`

Reads a whole file as bytes.

## `export function writeBytes(path: string, bytes: u8[]): void or IoError`

Replaces the file's contents with `bytes`, creating the file if needed.

## `export function appendBytes(path: string, bytes: u8[]): void or IoError`

Adds `bytes` to the end of the file, creating the file if needed.

## `export function exists(path: string): bool`

Whether a file exists and can be opened.

## `export function delete(path: string): void or IoError`

Deletes a file.

## `export function listDirectory(path: string): string[] or IoError`

The names of the entries in a directory, sorted, without `.` and `..`.

## `export function isDirectory(path: string): bool`

Whether `path` is an existing directory.

## `export function createDirectory(path: string): void or IoError`

Creates a directory, and any missing directories above it. A directory that already exists
is fine.

## `export function deleteDirectory(path: string, recursive: bool = false): void or IoError`

Deletes an empty directory, or with `recursive`, a directory and everything in it. Links
inside it are removed, never followed.

## `export function rename(path: string, destination: string): void or IoError`

Moves or renames a file or directory. A file already at `destination` is replaced.

## `export function copy(path: string, destination: string): void or IoError`

Copies a file. A file already at `destination` is replaced.

## `export function size(path: string): int or IoError`

A file's size in bytes.

## `export class File`

An open file. It closes when the last reference to it goes away.

- `path: string`
- `readLine(): string? or IoError`: The next line without its line break, or `null` at the end of the file.
- `write(text: string): void or IoError`
- `destructor()`
- `static open(path: string, mode: FileMode): File or IoError`

## `export function open(path: string, mode: FileMode): File or IoError`

Opens a file for reading, writing or appending.
