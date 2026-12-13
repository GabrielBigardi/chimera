# Module `std.random`

Random numbers. The functions of this module share one generator that the operating system
seeds, so every run differs; a `Generator` made from a seed gives the same numbers every time.

## `export struct Generator`

A pseudo-random sequence (xoshiro256**, seeded with SplitMix64). The same seed gives the same
numbers on every platform, which suits tests, replays and generated worlds.

- `constructor(seed: int)`
- `mut next(): u64`: The next 64 random bits.
- `mut between(low: int, high: int): int`: A whole number from `low` to `high`, both included: `between(1, 6)` rolls a die.
- `mut below(limit: int): int`: A whole number from 0 up to, but not including, `limit`, such as an index.
- `mut fraction(): float`: A fraction from 0 up to, but not including, 1.
- `mut chance(probability: float): bool`: `true` with the given probability, from 0 to 1.

## `export function between(low: int, high: int): int`

A whole number from `low` to `high`, both included: `random.between(1, 6)` rolls a die.

## `export function below(limit: int): int`

A whole number from 0 up to, but not including, `limit`, such as an index.

## `export function fraction(): float`

A fraction from 0 up to, but not including, 1.

## `export function chance(probability: float): bool`

`true` with the given probability, from 0 to 1.

## `export function pick<T>(items: T[]): T?`

A random item of `items`, or `null` when there are none.

## `export function shuffle<T>(mut items: T[])`

Puts `items` in a random order, each order equally likely.
