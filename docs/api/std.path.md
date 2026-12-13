# Module `std.path`

Paths of files and directories, as text. `/` separates the parts of a path everywhere; on
Windows `\` does too, and a path may start with a drive such as `C:` or a share such as
`\\server\share`. Functions that build paths use `/`, which every `std.fs` function accepts.

## `export function isAbsolute(path: string): bool`

Whether `path` starts from a root rather than the current directory.

## `export function join(base: string, name: string): string`

`name` inside `base`, or `name` itself when it's absolute.

## `export function joinAll(parts: string[]): string`

The parts joined in order: `joinAll(["a", "b", "c.txt"])` is `"a/b/c.txt"`.

## `export function fileName(path: string): string`

The last part: the file or directory name, such as `"notes.txt"`.

## `export function parent(path: string): string?`

The directory that holds `path`, or `null` for a root or a name with no directory.

## `export function stem(path: string): string`

The file name without its extension: `"report"` for `"docs/report.pdf"`.

## `export function fileExtension(path: string): string`

The extension without its dot, `"gz"` for `"logs.tar.gz"`, or `""` when there is none. A name
that starts with a dot, such as `".gitignore"`, has no extension.

## `export function withExtension(path: string, newExtension: string): string`

`path` with its extension replaced by `newExtension` (without a dot), or removed when it's `""`.

## `export function normalize(path: string): string`

`path` without `.` parts, doubled separators or `..` parts that a parent cancels, written
with `/`. A relative path keeps the `..` parts it starts with.

## `export function absolute(path: string): string`

`path` from the root, normalized.

## `export function relative(path: string, base: string): string?`

How to get from the directory `base` to `path`, such as `"../images/logo.png"`, or `null`
when they're on different drives.
