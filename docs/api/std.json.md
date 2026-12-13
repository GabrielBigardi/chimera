# Module `std.json`

JSON of any shape: `parse` reads JSON text into a `JsonValue`, and `format` writes one. Structs,
enums, lists and maps convert directly too, with `value.toJson()` and `Type.fromJson(text)`.

## `export enum JsonError impl Error`

A failure to read JSON text.

- `Invalid(reason: string)`
- `message: string`

## `export enum JsonValue`

JSON of any shape.

- `Null`
- `Bool(value: bool)`
- `Number(value: float)`
- `Text(value: string)`
- `Array(items: JsonValue[])`
- `Object(fields: Map<string, JsonValue>)`

## `export function parse(text: string): JsonValue or JsonError`

Reads JSON text of any shape.

## `export function format(value: JsonValue): string`

Writes a value as compact JSON text.
