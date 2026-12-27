# Module `std.process`

Running other programs: `run` waits for one and gives back its output, and `start` runs one
alongside this program, with pipes to talk to it. `exit` ends this program at once.
WebAssembly programs can't run others: there `run` and `start` throw `Failed`.

## `export enum ProcessError impl Error`

Failures of `run` and `start`, and of reading and writing a started program.

- `NotFound(program: string)`
- `Failed(program: string, reason: string)`
- `message: string`: What went wrong, for people.

## `export struct Output`

What a program wrote, and the code it ended with.

- `exitCode: int`
- `output: string`
- `errorOutput: string`
- `succeeded: bool`: Whether the program ended with exit code 0.

## `export function run(program: string, arguments: string[] = [], input: string = "", directory: string? = null, environment: Map<string, string?> = [:]): Output or ProcessError`

Runs `program` with `arguments`, waits for it to end and returns what it wrote to its output
and error streams. The program is found the way a shell finds commands; it reads `input` as
its standard input, and runs in `directory` when one is given. It has this program's environment
variables with the changes in `environment`, where `null` leaves one out. Other tasks keep
running in the meantime.

## `export function runAttached(program: string, arguments: string[] = [], directory: string? = null, environment: Map<string, string?> = [:]): int or ProcessError`

Runs `program` with `arguments` as a shell does: with this program's own input, output and error
streams, so it can talk to the user. Waits for it to end and returns its exit code. It's found
the way a shell finds commands, and runs in `directory` when one is given, with the changes to
its environment variables that `run` takes. Other tasks keep running in the meantime.

## `export function exit(code: int): never`

Ends the program at once with `code`, without waiting for tasks or running destructors.

## `export enum ErrorOutput`

Where a started program's error output goes.

- `Inherit`: To this program's error output.
- `Merge`: Into its output, so `readLine` and `read` see both in the order written.
- `Capture`: Kept for `readErrorLine` and `readError`. Read both streams (for example from two tasks), or a program that fills one while the other is read can stall.
- `Discard`: Nowhere.

## `export struct Child`

A program started with `start`, running alongside this one. Copies are the same program.
Reading and writing wait for the program without stopping other tasks.

- `program: string`: What was started, for messages.
- `id: int`: The process ID the operating system gave it.
- `write(bytes: u8[]): void or ProcessError`: Writes `bytes` to the program's input.
- `writeText(text: string): void or ProcessError`: Writes `text` as UTF-8.
- `writeLine(text: string): void or ProcessError`: Writes `text` and a line break.
- `closeInput()`: Ends the program's input, so it sees the end of what it reads.
- `readLine(): string? or ProcessError`: The next line of its output without the line break, or `null` once it has finished writing; bytes that aren't UTF-8 become U+FFFD.
- `read(limit: int = 65536): u8[] or ProcessError`: Up to `limit` bytes of its output, waiting for some; empty once it has finished writing.
- `readErrorLine(): string? or ProcessError`: The next line of its error output, when started with `errorOutput: .Capture`.
- `readError(limit: int = 65536): u8[] or ProcessError`: Up to `limit` bytes of its error output, when started with `errorOutput: .Capture`.
- `wait(): int`: Ends its input, waits for it to end, and gives its exit code.
- `running(): bool`: Whether it's still running.
- `kill()`: Ends it at once.

## `export function start(program: string, arguments: string[] = [], directory: string? = null, errorOutput: ErrorOutput = .Inherit, environment: Map<string, string?> = [:]): Child or ProcessError`

Starts `program` with `arguments` and returns at once, with pipes to its input and output, so
this program can talk to it while it runs. It's found the way a shell finds commands, and
runs in `directory` when one is given, with the changes to its environment variables that `run`
takes; `errorOutput` says where its errors go.
