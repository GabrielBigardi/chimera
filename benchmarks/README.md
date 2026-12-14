# Benchmarks

Seven small programs, each written in Chimera, C, Go and C#, that time the kinds of work real
programs do. [`run.ps1`](run.ps1) builds every version with optimizations, runs each a few times,
keeps the best wall-clock time and checks that all four print the same thing.

| Benchmark | What it measures |
| --- | --- |
| [`binarytrees`](binarytrees) | allocating and freeing millions of small objects: reference counting and the allocator |
| [`fannkuch`](fannkuch) | integer list indexing in tight loops |
| [`json`](json) | `toJson()` and `fromJson()` of a hundred thousand records (Chimera, Go and C# only) |
| [`mandelbrot`](mandelbrot) | a floating-point loop with no memory traffic |
| [`nbody`](nbody) | floating-point math on a list of structs |
| [`sort`](sort) | sorting three million integers |
| [`words`](words) | building strings, hashing them and counting them in a map |

## Running them

Install the tools you want to compare: `chi`, and any of clang, Go and the .NET SDK (languages
whose tools are missing are skipped). Then, from the repository root:

```powershell
./benchmarks/run.ps1
```

`-Filter nbody` runs only the benchmarks whose names contain `nbody`, `-Runs 5` changes how many
times each program runs, `-Timeout 60` stops a run that takes longer than 60 seconds, and
`-Chi path/to/chi.dll` uses a chi you built yourself. Build output goes to `benchmarks/build`.

## Results

Seconds, best of five runs, on Windows 11 with an AMD Ryzen 7 4800H: Chimera with
`chi build --release`, C with clang 20 at `-O2`, Go 1.27 and C# on .NET 10. C# times include
about 50 ms of .NET start-up. The second and third rounds of fixes below came between the two
Chimera columns before the last.

| Benchmark | Chimera | C | Go | C# | Chimera, before the second round | Chimera, first run |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| binarytrees | 1.25 | 2.72 | 1.27 | 1.27 | 1.93 | 8.06 |
| fannkuch | 0.12 | 0.11 | 0.10 | 0.17 | 0.22 | 1.35 |
| json | 0.18 | – | 0.19 | 0.54 | 0.44 | over 60 |
| mandelbrot | 0.16 | 0.16 | 0.16 | 0.21 | 0.16 | 0.20 |
| nbody | 0.31 | 0.30 | 0.39 | 0.58 | 0.60 | 4.27 |
| sort | 0.23 | 0.38 | 0.27 | 0.37 | 0.23 | over an hour |
| words | 0.09 | 0.10 | 0.08 | 0.13 | 0.22 | 0.45 |

C programs allocate with the system's `malloc`, which is slower on Windows than the free lists
Chimera uses for small objects, so C trails in `binarytrees`. Go and C# reclaim a dead tree
without visiting its nodes, where reference counting frees each node, but a Chimera node is small
enough now (48 bytes, against Go's 16) that this costs no more than their garbage collection.

## What made Chimera faster

The first run of these benchmarks (the last column) found five problems, all fixed:

- `sorted()` and `sortBy()` used an insertion sort, which took over an hour on three million
  numbers. They now use a stable merge sort in the runtime, which compares 64-bit numbers inline
  and sorts numbers by their own value in place.
- `toJson()` joined its pieces by copying the text so far each time, and the JSON reader made a
  buffer as large as the rest of the document for every string it read. Both took time that grew
  with the square of the document's size. Text is now appended in place, and a string without
  escapes is copied straight from the document.
- Every object came from `calloc`. Small objects now come from free lists kept per size class.
- List indexing, list length and reference counting were calls into the runtime. Release builds
  now do the common case inline and only call the runtime for the unusual case (an index out of
  range, a count reaching zero).
- Reading `list[i]` or `point.x` took and dropped a reference to the list or struct. When nothing
  that runs in between can change the variable, it's now read without one, and writing
  `list[i] = value` no longer keeps the list alive with a reference when `value` can't replace it.

A second round brought `fannkuch` and `nbody` to C's speed and `json` and `words` past Go's:

- A loop that calls nothing (other than `std.math`) and doesn't share, resize or replace a list
  makes the lists it writes unique once, before it runs, and reads each list's length and
  elements once, so each access is a range check and a load or store, as in C. Before, every
  write checked whether the list was shared, and every access read the list again.
- An index out of range tells LLVM it doesn't come back, so LLVM can merge and move range checks.
- `math.sqrt`, `floor`, `ceil`, `trunc` and `round` are processor instructions, and the other
  `std.math` functions no longer make LLVM forget what it knew about memory.
- `"word{n}"` built its text a piece at a time, allocating a new string for each piece and one
  for the number. It's now one runtime call that writes numbers itself and allocates once.
- Printing a float tried each precision with `snprintf` and `strtod` until the number read back
  the same, up to 17 times. Short decimals like `12345.75`, most of what programs print, are now
  found with integer arithmetic; checked to give the same text for 24 million numbers.
- Comparing a variable or passing it to a function no longer takes a reference to it, since the
  function called takes its own.

A third round halved the size of objects, which brought `binarytrees` from 1.83 to 1.25:

- A class object had three hidden words before its fields: its weak cell, a lock for objects
  shared between tasks, and a word for the leak report. It now has one, pointing at a record
  made the first time the object needs a weak reference or a lock; debug builds add a second,
  for the leak report.
- Each block of memory started with 16 bytes holding its size and size class; it now holds only
  its size, in 8 bytes, which gives the size class too.
- An optional string, list, map, set or object was a flag and a pointer, 16 bytes. Since those
  are never null, it's now the pointer alone, null for none, as in Swift and Rust.
