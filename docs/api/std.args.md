# Module `std.args`

Command-line arguments: flags such as `-v` and `--verbose`, options with values such as
`--name Ana`, `--name=Ana`, `-n Ana` or `-nAna`, and positional arguments. Short flags can be
combined (`-vq`), `--` makes everything after it positional, and `-h` and `--help` ask for
the help that `help()` writes.

## `export enum ArgsError impl Error`

- `HelpRequested(help: string)`: `-h` or `--help` was given; `help` is the text to show.
- `UnknownOption(option: string)`
- `MissingValue(option: string)`
- `UnexpectedValue(option: string)`: A flag was given a value, as in `--verbose=yes`.
- `MissingArgument(name: string)`
- `UnexpectedArgument(value: string)`
- `InvalidNumber(option: string, value: string)`
- `message: string`: What went wrong, for people.

## `export struct Parser`

The command line a program accepts, built up a flag, option and argument at a time:

```chimera
var parser := args.Parser(name: "greet", description: "Says hello.")
    .flag("loud", short: "l", help: "Shout")
    .option("name", short: "n", help: "Who to greet", fallback: "world")
    .argument("files", help: "Files to read", required: false, many: true)
```

- `name: string`: The program's name, for the help.
- `description: string = ""`
- `flag(long: string, short: string = "", help: string = ""): Parser`: A flag, true when given, such as `--verbose` or `-v`.
- `option(long: string, short: string = "", help: string = "", fallback: string? = null, valueName: string = "value"): Parser`: An option with a value, such as `--name Ana`, and the value it has when not given.
- `argument(name: string, help: string = "", required: bool = true, many: bool = false): Parser`: A positional argument, in the order they're declared. One with `many` takes every argument left, so it comes last.
- `parse(given: string[]): Parsed or ArgsError`: Reads the arguments a program was given, without the program's own name.
- `parseOrExit(given: string[]): Parsed`: Like `parse`, but for `-h` and `--help` prints the help and exits with code 0, and for a mistake prints it with a hint to standard error and exits with code 2.
- `help(): string`: The usage and a line for each argument and option.

## `export struct Parsed`

What a command line said, read by `Parser.parse`.

- `positionals: string[]`: Every positional argument, in order.
- `flag(long: string): bool`: Whether the flag `long` was given.
- `count(long: string): int`: How many times the flag `long` was given, as in `-vvv`.
- `option(long: string): string?`: The last value given for the option `long`, or its fallback, or `null`.
- `optionValues(long: string): string[]`: Every value given for the option `long`, as in `-I a -I b`.
- `integer(long: string): int? or ArgsError`: The option `long` as a whole number, or `null` when it has no value.
- `argument(name: string): string?`: The positional argument `name`, or `null` for an optional one that wasn't given.
- `argumentValues(name: string): string[]`: Every value of the argument `name`, which takes `many`.
