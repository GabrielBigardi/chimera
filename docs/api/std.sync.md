# Module `std.sync`

`Channel<T>`, a queue that tasks use to pass values to each other in order.

## `export struct Channel<T>`

Passes values between tasks (17.8). Copies of a channel share the same queue.

- `send(value: T)`
- `receive(): T?`: The next value, waiting for one if needed; `null` once the channel is closed and empty.
- `close()`
