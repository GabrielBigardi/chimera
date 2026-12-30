# Module `std.csv`

Comma-separated values (RFC 4180): fields in double quotes can hold separators, line breaks
and doubled `""` quotes. Lines end in `\n` or `\r\n`, blank lines are skipped, and a leading
UTF-8 byte order mark, as Excel writes, is ignored.

## `export enum CsvError impl Error`

A failure to read CSV text.

- `UnclosedQuote(line: int)`: A quoted field that starts on this line never ends.
- `TextAfterQuote(line: int)`: Something other than a separator or line break follows a closing quote.
- `WrongFieldCount(line: int, expected: int, found: int)`: A row with a different number of fields from the header, in `records`.
- `message: string`: What went wrong, for people.

## `export struct Reader`

Reads rows one at a time, so that only the rows you keep take memory. `reader` makes one. Copies of a reader share their
place in the text.

- `next(): string[]? or CsvError`: The next row's fields, or `null` after the last row.
- `line: int`: The line that the last row started on, from 1.

## `export function reader(text: string, separator: string = ","): Reader`

A reader of the rows of `text`, from the first one.

## `export function parse(text: string, separator: string = ","): string[][] or CsvError`

The rows of `text`, each a list of fields.

## `export function records(text: string, separator: string = ","): Map<string, string>[] or CsvError`

The rows after the first, each a map from the first row's names to its fields.

## `export function format(rows: string[][], separator: string = ",", lineBreak: string = "\n"): string`

CSV text for `rows`, quoting only the fields that need it, with `lineBreak` after each row.

## `export function formatRecords(header: string[], records: Map<string, string>[], separator: string = ",", lineBreak: string = "\n"): string`

CSV text with a header row of `header`, then a row for each record; a missing field is empty.

## `export function quote(field: string, separator: string = ","): string`

`field` as it's written in CSV: in double quotes, with its quotes doubled, when it holds the
separator, a quote or a line break.
