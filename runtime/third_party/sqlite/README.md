# SQLite

`sqlite3.c` and `sqlite3.h` are SQLite 3.55.0's amalgamation, unchanged, from
<https://www.sqlite.org/2026/sqlite-amalgamation-3550000.zip> (SHA3-256
`d1ae05ff834bde94ce8d795034d3727ea12fae09711b96703539ba580b824214`). SQLite is in the public
domain: <https://www.sqlite.org/copyright.html>.

The runtime compiles it with the options in `runtime/CMakeLists.txt`, and `runtime/src/sqlite.c`
gives `std.sqlite` what it needs. To update it, replace both files with a newer amalgamation's and
change the version here and in `std/sqlite.chi`.
