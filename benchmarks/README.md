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

Seconds, best of three runs, on Windows 11 with an AMD Ryzen 7 4800H: Chimera with
`chi build --release`, C with clang 20 at `-O2`, Go 1.27 and C# on .NET 10. C# times include
about 50 ms of .NET start-up.

| Benchmark | Chimera | C | Go | C# | Chimera, first run |
| --- | ---: | ---: | ---: | ---: | ---: |
| binarytrees | 1.90 | 2.74 | 1.26 | 1.40 | 8.06 |
| fannkuch | 0.22 | 0.11 | 0.10 | 0.17 | 1.35 |
| json | 0.44 | – | 0.19 | 0.51 | over 60 |
| mandelbrot | 0.16 | 0.16 | 0.16 | 0.21 | 0.20 |
| nbody | 0.59 | 0.30 | 0.39 | 0.57 | 4.27 |
| sort | 0.23 | 0.38 | 0.27 | 0.38 | over an hour |
| words | 0.21 | 0.10 | 0.08 | 0.13 | 0.45 |

C programs allocate with the system's `malloc`, which is slower on Windows than the free lists
Chimera uses for small objects, so C trails in `binarytrees`. Go and C# win there because their
garbage collectors reclaim a dead tree without visiting its nodes, where reference counting frees
each node.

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
