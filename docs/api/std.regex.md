# Module `std.regex`

Regular expressions. A search takes time in proportion to the text's length, whatever the
pattern, so there are no backreferences or lookaround. See 21.4 for the syntax; one-line raw
strings such as `"""\d{4}-\d{2}"""` hold patterns without escapes.

## `export enum RegexError impl Error`

A pattern that can't be compiled.

- `Invalid(pattern: string, reason: string)`
- `message: string`: What went wrong, for people.

## `export struct Match`

Where a pattern matched, and what each group captured.

- `text: string`: The matched text.
- `start: int`: Where the match starts and ends in the searched text, counted in characters.
- `end: int`
- `groups: string?[]`: What each group captured, from group 1; `null` for a group that took no part.
- `groupNames: string[]`: Each group's name, from group 1; empty for a group without one.
- `group(number: int): string?`: The whole match for 0, or what group `number` captured.
- `named(name: string): string?`: What the group written `(?<name>...)` captured.

## `export struct Regex`

A compiled pattern. Compile it once and use it many times; copies share it, across tasks too.

- `pattern: string`
- `groupNames: string[]`: Each group's name, from group 1; empty for a group without one.
- `isMatch(text: string): bool`: Whether the pattern matches anywhere in `text`.
- `find(text: string, start: int = 0): Match?`: The first match at or after character `start`.
- `findAll(text: string): Match[]`: Every match, left to right, without overlaps.
- `fullMatch(text: string): Match?`: The match of all of `text`, or `null` when the pattern doesn't cover it from start to end.
- `replace(text: string, replacement: string): string`: `text` with every match replaced. In `replacement`, `$1` or `${1}` is a group's text, `${name}` a named group's, `$0` the whole match and `$$` a dollar sign.
- `replaceFirst(text: string, replacement: string): string`: `text` with the first match replaced, as in `replace`.
- `replaceWith(text: string, change: (Match) => string): string`: `text` with every match replaced by what `change` returns for it.
- `split(text: string): string[]`: The pieces of `text` between matches. An empty match at the very start or end doesn't make an empty piece there.

## `export function compile(pattern: string): Regex or RegexError`

Compiles `pattern`.

## `export function escape(text: string): string`

`text` with every character that means something in a pattern escaped, to match it literally.
