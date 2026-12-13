# Module `std.prelude`

Always available, with no import: `Outcome`, which `capture` returns, and `Iterator<T>`, which
lets `for` loop over any type that implements it.

## `export enum Outcome<T, E>`

The result of `capture`: either the action's value or the error it threw (16.10).

- `Success(value: T)`
- `Failure(error: E)`

## `export interface Iterator<T>`

A source of values for `for` loops: each call to `next` gives the next value, or `null` once
there are no more (8.4). A loop works on a copy, so looping over a struct iterator doesn't
use it up.

- `mut next(): T?`
