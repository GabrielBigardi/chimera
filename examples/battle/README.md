# A million soldiers

Two armies of 500,000 soldiers deploy as blobs on either side of the field, flow toward each
other along flow fields like two liquids, and fight where they meet. A release build runs each
frame's simulation in about 15 ms on a laptop, and all million soldiers are drawn with one
instanced draw call, on top of [raylib](https://www.raylib.com).

It shows how to write data-oriented code in Chimera, the way games do:

- **A structure of arrays.** Each soldier property is its own list: `x`, `y`, `vx`, `vy` and
  `health` are `f32[]`, `team` is `u8[]`, `cell` is `i32[]`. A pass reads only the lists it
  needs, each one contiguous memory.
- **Passes that are plain loops over lists.** In [`src/battle.chi`](src/battle.chi), a
  `Battlefield` struct holds the lists, and its `mut advance()` method runs a frame by passing
  its own fields to each pass as `mut` parameters, as in `bin(alive, x, y, team, mut cell,
  mut counts)`. The passes' loops call nothing, so release builds read and write the elements
  directly, as C does with arrays. In a loop like `for (i in 0..<alive)`, an index like `x[i]`
  is checked once, before the loop.
- **A grid** of 4×4-pixel cells counts each army's soldiers per cell (`bin`). From that,
  `flow` builds a flow field per army, a breadth-first search from every cell holding enemies,
  then the slope of the distance, and a crowd pressure that grows with the square of how
  packed a cell is, so the armies spread sideways and back instead of piling up. `step` moves
  every soldier along its flow field and the pressure, and soldiers in a cell with enemies take
  damage in proportion to enemies over friends. `bury` packs the living into the front of the
  lists.
- **Sorting for the cache.** Every four frames a counting sort reorders the soldiers by cell,
  so the soldiers `step` reads one after another look up the same few grid cells. Each list
  then trades places with its sorted copy, `(x, sortedX) = (sortedX, x)`, so nothing is copied
  or allocated. S turns the sort off, to see what it's worth.
- **One draw call.** [`src/gpu.chi`](src/gpu.chi) copies the `x`, `y`, `team` and `health`
  lists straight from their memory into four GPU buffers with `list.pointer`, and
  `rlDrawVertexArrayInstanced` draws a square per soldier: the GPU repeats one 6-vertex square
  per instance, reading each soldier's values from the buffers. The shader's settings go to
  OpenGL from fixed-size arrays with `array.pointer`.
- **The faster GPU.** `src/gpu.chi` exports `NvOptimusEnablement` and
  `AmdPowerXpressRequestHighPerformance` with `@export`, which ask laptops with two GPUs for the
  faster one.

## Getting raylib

The battle links raylib 6.2 from `vendor/raylib`, which git ignores, as
[Orb Catcher](../orb_catcher) does; its README says which release to download for each system.
On Windows, from this folder:

```powershell
Invoke-WebRequest https://github.com/raysan5/raylib/releases/download/6.2/raylib-6.2_win64_msvc16.zip -OutFile raylib.zip
Expand-Archive raylib.zip vendor; Rename-Item vendor/raylib-6.2_win64_msvc16 raylib; Remove-Item raylib.zip
```

## Running it

```powershell
chi run --release
chi test
```

Space pauses, S turns the sort by cell on and off, R deploys new armies.
`chi run --release -- --per-side 200000` changes the armies' size, `--uncapped` lifts the cap of
60 frames a second, and `--frames 900 --screenshot battle.png` saves frame 900 and prints the
timings.

## Against C

[`compare/battle.c`](compare/battle.c) is the same simulation in C, line for line. Both end with
the same survivors, so they compute the same battle. `--headless 300` runs 300 frames with no
window and prints each pass's average time:

```powershell
chi build --release
.\build\battle.exe --headless 300
clang -O2 compare/battle.c -o build/battle-c.exe
.\build\battle-c.exe 300
```

Milliseconds per frame with a million soldiers, on a Ryzen 7 4800H, with C built by the clang
20 that `chi` uses. Built with `-DSAFE`, the C version makes the checks Chimera keeps in a
release build:

| Pass | C | C with Chimera's checks | Chimera |
| --- | ---: | ---: | ---: |
| bin | 1.5 | 2.6 | 2.0 |
| flow | 1.5 | 1.7 | 1.8 |
| step | 7.1 | 7.5 | 7.0 |
| bury | 1.0 | 0.9 | 1.1 |
| sort | 1.9 | 1.9 | 1.9 |
| total | 13.0 | 14.8 | 13.7 |

Most of the difference is what safety costs in any language. Chimera checks an index once, before
the loop, when it's the loop's counter plus something the loop doesn't change, like `x[i]` or
`counts[cells + c]`, along with the arithmetic that works it out, and integer arithmetic LLVM can
prove safe isn't checked at all. What's left
depends on data: `counts[team * cells + c]` reads `c` from a list, so no compiler can tell it's in
range, and Rust checks it too. C skips those checks, and an index out of range there reads or
writes some other memory instead of stopping the program.

Chimera's checks cost less than the C version's. In `bin`, `as int` compares the integer the
processor's conversion gives, once, where the C version compares the float twice before converting
it. In `step`, `chi` undoes an optimization of LLVM's that packs a soldier's x and y together, only
to pick them apart again at the edges of the field; clang keeps it.
