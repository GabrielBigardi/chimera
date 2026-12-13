# Orb Catcher

A small arcade game written in Chimera on top of [raylib](https://www.raylib.com). Move the
basket with the arrow keys or A and D, catch the falling orbs (gold ones are worth five times
as much, and every five catches in a row raise the multiplier), and keep away from the rocks:
the third rock ends the game. P pauses, Enter starts again, Escape quits. The best score is
saved next to the program.

It shows how Chimera uses a C library:

- `chimera.toml` lists raylib and the system libraries it needs under `[native]`, for each
  operating system.
- [`src/raylib.chi`](src/raylib.chi) declares the C functions with `@extern("C", "Name")`, and
  the `@layout("C")` structs `Color`, `Vector2` and `Rectangle` that they take and return by
  value. Its exported functions wrap them, so the rest of the game has no `unsafe` code.
- [`src/game.chi`](src/game.chi) holds the rules and never touches raylib, so `chi test` can
  play the game without a window.
- [`src/main.chi`](src/main.chi) closes the window with `defer raylib.closeWindow()` right
  after opening it, so the cleanup sits next to the setup and runs however `main` ends.

## Getting raylib

The game links raylib 6.2 from `vendor/raylib`, which git ignores. Download the release for
your system from <https://github.com/raysan5/raylib/releases/tag/6.2> and unpack it so that
`vendor/raylib/lib` holds the library:

| System | Release file | Library |
| --- | --- | --- |
| Windows x64 | `raylib-6.2_win64_msvc16.zip` | `vendor/raylib/lib/raylib.lib` |
| Linux x64 | `raylib-6.2_linux_amd64.tar.gz` | `vendor/raylib/lib/libraylib.a` |
| macOS | `raylib-6.2_macos.tar.gz` | `vendor/raylib/lib/libraylib.a` |

On Windows, from this folder:

```powershell
Invoke-WebRequest https://github.com/raysan5/raylib/releases/download/6.2/raylib-6.2_win64_msvc16.zip -OutFile raylib.zip
Expand-Archive raylib.zip vendor; Rename-Item vendor/raylib-6.2_win64_msvc16 raylib; Remove-Item raylib.zip
```

Linux also needs the OpenGL and X11 development packages, for example
`sudo apt install libgl1-mesa-dev libx11-dev`.

The Windows build of raylib uses the DLL C runtime, so the manifest sets
`c-runtime = "dynamic"` under `[native.windows]`.

## Running it

```powershell
chi run
chi test
```

`chi run -- --demo` lets the computer play for twelve seconds; `--seconds 30` changes how long,
and `--screenshot shot.png` saves the last frame.
