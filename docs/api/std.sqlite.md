# Module `std.sqlite`

SQLite databases: a file, or a database in memory, that SQL reads and changes. SQLite 3.55 is
part of every program that uses this module, on every system, so nothing needs installing.
Values go in SQL as `?` and come as a list, which keeps them out of the SQL text:
`db.query("SELECT name FROM users WHERE id = ?", [42])`.

Tasks can share a `Database`: each call runs whole, one at a time, and other tasks keep running
while a query waits. A transaction should have a connection of its own, since another task's
statements on a shared one would join it.

## `export enum SqliteError impl Error`

A failure of a database or a statement.

- `CannotOpen(path: string, reason: string)`: The database couldn't be opened or created.
- `Constraint(reason: string)`: A statement broke a constraint: `UNIQUE`, `NOT NULL`, `CHECK` or a foreign key.
- `Busy`: Another connection kept the database locked for five seconds.
- `Closed`: The database was closed.
- `Failed(reason: string)`: Anything else, such as SQL that doesn't compile or the wrong number of parameters.
- `message: string`: What went wrong, for people.

## `export enum Value`

A value that SQLite stores: what a row holds, and what a parameter gives.

- `Null`
- `Integer(value: int)`
- `Real(value: float)`
- `Text(value: string)`
- `Blob(bytes: u8[])`

## `export interface Parameter`

What a `?` in SQL can take: `int`, `float`, `string`, `bool` (stored as 1 or 0), and a
`Value`, such as `.Null` or `.Blob(bytes)`.

- `sqliteValue: Value`

## `export extension int impl Parameter`

- `sqliteValue: Value`

## `export extension float impl Parameter`

- `sqliteValue: Value`

## `export extension string impl Parameter`

- `sqliteValue: Value`

## `export extension bool impl Parameter`

- `sqliteValue: Value`

## `export extension Value impl Parameter`

- `sqliteValue: Value`

## `export struct Row`

One row of a query's result.

- `columns: string[]`: The columns' names, as the query gives them; `AS` renames one.
- `values: Value[]`: The values, in the columns' order.
- `declaredTypes: string[]`: The types the columns were declared with in their tables, such as `INTEGER` or `BOOLEAN`, in the columns' order; empty for a column the query computes.
- `value(column: string): Value?`: The value in `column`, or `null` when the row has no such column.
- `integer(column: string): int?`: The integer in `column`, or `null` when it's `NULL`, another type or not a column.
- `real(column: string): float?`: The number in `column`, an integer or a real, or `null` when it's neither.
- `text(column: string): string?`: The text in `column`, or `null` when it isn't text.
- `blob(column: string): u8[]?`: The bytes in `column`, or `null` when it isn't a blob.
- `boolean(column: string): bool?`: Whether the integer in `column` isn't 0, or `null` when it isn't an integer.
- `json: string`: The row as a JSON object, each column a member, so `Type.fromJson(row.json)` makes a struct of it: integers and reals are numbers, but `true` or `false` in a column declared `BOOLEAN`; text is a string, a blob is an array of bytes and `NULL` is `null`.

## `export struct Database`

A connection to a SQLite database. Copies, such as one given to a task, are the same
connection, which closes on `close()` or when the last copy goes away.

- `path: string`: The path it was opened with.
- `execute(sql: string, parameters: Parameter[] = []): int or SqliteError`: Runs `sql` and gives the number of rows it changed. Without parameters, `sql` can hold several statements, such as a schema, and the count is the last one's.
- `query(sql: string, parameters: Parameter[] = []): Row[] or SqliteError`: Runs a query and gives every row it returns.
- `first(sql: string, parameters: Parameter[] = []): Row? or SqliteError`: The first row a query returns, or `null` when it returns none.
- `lastInsertId: int`: The id SQLite gave the row that this connection's last `INSERT` added: its `INTEGER PRIMARY KEY`.
- `transaction(work: () => void or SqliteError): void or SqliteError`: Runs `work` in a transaction: when it finishes, its changes stay, and when it throws, none of them do and the error goes on.
- `close()`: Closes the connection, once a call another task is making finishes. Calls after this throw `SqliteError.Closed`.

## `export function open(path: string): Database or SqliteError`

Opens the database at `path`, creating the file when it isn't there; `":memory:"` gives a new
database that lives in memory until it's closed. While another connection has it locked,
a statement waits up to five seconds before `SqliteError.Busy`.

## `version: string`

The version of SQLite in this program, such as `3.55.0`.
