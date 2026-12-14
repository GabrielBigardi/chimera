# Module `std.env`

The program's surroundings: environment variables, the program's own path, the directory it
runs in, and the operating system.

## `export function get(name: string): string?`

The value of an environment variable, or `null` when it isn't set.

## `programPath: string`

The full path of the running program; in WebAssembly, the name the host started it with.

## `currentDirectory: string`

The directory the program runs in, which relative paths start from.

## `os: string`

The operating system: `"windows"`, `"linux"` or `"macos"`.
