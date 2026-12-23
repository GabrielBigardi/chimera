#!/bin/bash
# Downloads what a wasi-wasm target kit is built from, pinned and checked by SHA-256: the source of
# wasi-libc, WASI's C library, and LLVM's compiler-rt builtins for wasm32 from the wasi-sdk release
# of the same version. Prints the two variables scripts/build-target-kit.sh needs, to evaluate:
#
#   eval "$(bash scripts/fetch-wasi.sh /tmp/wasi)"
#   bash scripts/build-target-kit.sh wasi-wasm
set -euo pipefail
directory=${1:?usage: scripts/fetch-wasi.sh directory}
mkdir -p "$directory"
directory=$(cd "$directory" && pwd)
fetch() { # url, file, SHA-256
    [ -f "$directory/$2" ] || curl -fsSL --retry 3 -o "$directory/$2" "$1"
    echo "$3  $directory/$2" | sha256sum -c - >&2
    tar -xzf "$directory/$2" -C "$directory"
}
fetch https://github.com/WebAssembly/wasi-libc/archive/refs/tags/wasi-sdk-34.tar.gz wasi-libc.tar.gz \
    21bc47f96cf0eb535e532697dce4cdfdbc91f59223bdc00d8495d191888c5fe8
fetch https://github.com/WebAssembly/wasi-sdk/releases/download/wasi-sdk-34/libclang_rt-34.0.tar.gz libclang_rt.tar.gz \
    eee3e634dcf71aa22b1333391623cf5c9965a637dc428a27b1a858c026c587f1
printf 'export WASI_LIBC_SOURCE=%q WASI_BUILTINS=%q\n' "$directory/wasi-libc-wasi-sdk-34" \
    "$directory/libclang_rt-34.0/wasm32-unknown-wasip1/libclang_rt.builtins.a"
