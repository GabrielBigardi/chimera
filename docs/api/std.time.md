# Module `std.time`

Time: the current wall-clock `Instant`, `Duration`s, calendar dates and times (`DateTime`) in
UTC, local time or any offset, `sleep`, and `stopwatch`, a clock for timing work.

## `export struct Instant`

A point in wall-clock time, counted in milliseconds since 1970-01-01 UTC.

- `milliseconds: int`
- `since(earlier: Instant): Duration`: The time that passed between `earlier` and this instant.
- `plus(duration: Duration): Instant`
- `minus(duration: Duration): Instant`
- `utc: DateTime`: This instant on the calendar, in UTC.
- `local: DateTime`: This instant on the calendar, in the computer's time zone, daylight saving time included.
- `at(offsetMinutes: int): DateTime`: This instant on the calendar at a fixed offset from UTC, in minutes east of it.

## `export struct Duration`

A length of time in milliseconds.

- `milliseconds: int`
- `seconds: float`

## `export struct DateTime`

A date and time of day as a calendar shows it, with the offset from UTC it's written in. Two
values for the same moment at different offsets aren't equal; compare their `instant`s.

- `year: int`
- `month: int`: 1 for January to 12 for December.
- `day: int`
- `hour: int = 0`
- `minute: int = 0`
- `second: int = 0`
- `millisecond: int = 0`
- `offsetMinutes: int = 0`: Minutes east of UTC: 0 for UTC, 60 for UTC+01:00, -300 for UTC-05:00.
- `instant: Instant`: The moment this date and time names.
- `weekday: int`: The day of the week, from 1 for Monday to 7 for Sunday (ISO 8601).
- `dayOfYear: int`: The day of the year, from 1 to 366.
- `isValid: bool`: Whether the fields name a real date and time, such as no February 30.
- `iso: string`: ISO 8601 text, such as `2026-12-11T19:18:48Z` or `2026-12-11T20:18:48.250+01:00`.
- `format(pattern: string): string`: Text from a pattern: `yyyy` year, `MM` month, `MMM` and `MMMM` its name, `dd` day, `EEE` and `EEEE` the weekday's name, `HH` hour, `mm` minute, `ss` second, `SSS` millisecond and `Z` the offset. Single letters such as `M` drop the leading zero, and text in single quotes is copied as it is.
- `addingDays(count: int): DateTime`: The same time of day `count` days later, or earlier when negative.
- `addingMonths(months: int): DateTime`: The same day and time `months` later, or earlier when negative; a day past the end of the new month, such as January 31 plus a month, moves back to its last day.

## `export function isLeapYear(year: int): bool`

Whether `year` has a February 29.

## `export function daysInMonth(year: int, month: int): int`

How many days `month`, from 1 to 12, has in `year`.

## `export function seconds(count: int): Duration`

## `export function minutes(count: int): Duration`

## `export function hours(count: int): Duration`

## `export function days(count: int): Duration`

## `export function parseIso(text: string): DateTime?`

Reads ISO 8601 text: a date such as `2026-12-11`, or a date and time such as
`2026-12-11T19:18`, `2026-12-11 19:18:48.5` or `2026-12-11T19:18:48+01:00`. A time without an
offset or `Z` is taken as UTC. Text that isn't a valid date is `null`.

## `export struct Stopwatch`

Measures time on a clock that only moves forward, for timing work: unlike `now()`, it doesn't
jump when the system clock is set. Start one with `stopwatch()`.

- `elapsed: Duration`: The time since it started or was restarted, in whole milliseconds.
- `seconds: float`: The time since it started or was restarted, in seconds, to the nanosecond.
- `mut restart()`: Starts counting again from zero.

## `export function stopwatch(): Stopwatch`

A stopwatch that starts now.

## `export function now(): Instant`

The current wall-clock time.

## `export function sleep(milliseconds: int)`

Pauses the current task for at least `milliseconds`; other tasks keep running.
