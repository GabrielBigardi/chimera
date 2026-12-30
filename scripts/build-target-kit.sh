#!/bin/bash
# Builds a Linux or WebAssembly target kit: everything chi needs to link programs for that target
# on any machine (chi build --target linux-x64), with no C library of the target installed there.
#
#   scripts/build-target-kit.sh linux-x64 [output directory]
#   WASI_LIBC_SOURCE=... WASI_BUILTINS=... scripts/build-target-kit.sh wasi-wasm [output directory]
#
# scripts/fetch-wasi.sh downloads what those two name and prints them.
#
# A wasi-wasm kit holds the runtime compiled for WebAssembly, and WASI's C library, wasi-libc, built
# from its source (WASI_LIBC_SOURCE, such as the wasi-sdk-34 tag of github.com/WebAssembly/wasi-libc)
# with LLVM's compiler-rt builtins for wasm32 (WASI_BUILTINS, the wasm32-wasip1 libclang_rt.builtins.a
# of a wasi-sdk release). Programs link statically, so the kit is all they need.
#
# The kit holds the Chimera runtime compiled for the target, the entry point every program starts
# at (runtime/targets/linux/start.S), and stand-ins for glibc's shared libraries. A stand-in has
# the names, versions, types and sizes of the real library's symbols and nothing else, which is
# all a linker needs; programs use the target's real glibc when they run. A program needs a glibc
# at least as new as the versions of the functions it calls, so each function gets the newest
# version it had in glibc CHIMERA_GLIBC (2.35, Ubuntu 22.04, by default), and functions newer than
# that are left out: programs run on that glibc and later, whatever glibc builds the kit. Needs
# clang 20, CMake, Ninja and readelf; linux-arm64 also needs the arm64 glibc
# (libc6-dev-arm64-cross) and lld.
set -euo pipefail
rid=${1:?usage: scripts/build-target-kit.sh linux-x64|linux-arm64|wasi-wasm [output directory]}
repo=$(cd "$(dirname "$0")/.." && pwd)
out=${2:-$repo/build/targets/$rid}
cc=${CHIMERA_CLANG:-$(command -v clang-20 || command -v clang)}
# chi links a kit only if its runtime has the interface chi generates code for (runtimeFingerprint in toolchain.chi).
fingerprint=$(tr -d '\r' < "$repo/runtime/include/chi_runtime.h" | sha256sum | cut -c1-16)
version=$(sed -n 's/^export var version := "\(.*\)"$/\1/p' "$repo/selfhost/chi/src/toolchain.chi")

if [[ $rid == wasi-wasm ]]; then
    : "${WASI_LIBC_SOURCE:?set WASI_LIBC_SOURCE to the source of wasi-libc}" "${WASI_BUILTINS:?set WASI_BUILTINS to the wasm32-wasip1 libclang_rt.builtins.a}"
    ar=$(command -v llvm-ar-20 || command -v llvm-ar)
    work=$repo/build/kit-work/$rid
    rm -rf "$work" "$out"
    mkdir -p "$work/runtime" "$out"
    # wasi-libc, for WASI 0.1 (wasip1), static only.
    cmake -S "$WASI_LIBC_SOURCE" -B "$work/wasi-libc" -G Ninja -DCMAKE_C_COMPILER="$cc" -DCMAKE_AR="$ar" -DTARGET_TRIPLE=wasm32-wasip1 \
        -DBUILTINS_LIB="$WASI_BUILTINS" -DBUILD_SHARED=OFF -DBUILD_TESTS=OFF -DSETJMP=OFF -DCMAKE_INSTALL_PREFIX="$work/sysroot" > /dev/null
    cmake --build "$work/wasi-libc" > /dev/null
    cmake --install "$work/wasi-libc" > /dev/null
    flags=(--target=wasm32-wasip1 --sysroot="$work/sysroot" -O2 -DNDEBUG -std=c11 -ffunction-sections -fdata-sections -I "$repo/runtime/include" -I "$repo/runtime/third_party/sqlite")
    for source in "$repo"/runtime/src/*.c; do
        "$cc" "${flags[@]}" -Wall -Wextra -Wpedantic -Werror -c "$source" -o "$work/runtime/$(basename "$source" .c).o"
    done
    # SQLite, with the options runtime/CMakeLists.txt gives it, single-threaded as WASI is.
    "$cc" "${flags[@]}" -w -DSQLITE_DQS=0 -DSQLITE_DEFAULT_MEMSTATUS=0 -DSQLITE_OMIT_DEPRECATED -DSQLITE_OMIT_LOAD_EXTENSION \
        -DSQLITE_OMIT_SHARED_CACHE -DSQLITE_LIKE_DOESNT_MATCH_BLOBS -DSQLITE_ENABLE_FTS5 -DSQLITE_ENABLE_MATH_FUNCTIONS -DSQLITE_THREADSAFE=0 \
        -c "$repo/runtime/third_party/sqlite/sqlite3.c" -o "$work/runtime/sqlite3.o"
    "$ar" rcs "$out/libchimera_runtime.a" "$work"/runtime/*.o
    cp "$work/sysroot/lib/wasm32-wasip1/libc.a" "$work/sysroot/lib/wasm32-wasip1/crt1-command.o" "$out/"
    cp "$WASI_BUILTINS" "$out/libclang_rt.builtins.a"
    for license in "$WASI_LIBC_SOURCE"/LICENSE*; do cp "$license" "$out/wasi-libc-$(basename "$license").txt"; done
    printf 'chi %s\nruntime %s\ntarget %s\nC library wasi-libc, for WASI 0.1\n' "$version" "$fingerprint" "$rid" > "$out/kit.txt"
    echo "built the $rid kit in $out"
    exit 0
fi

case $rid in
    linux-x64) triple=x86_64-unknown-linux-gnu; loader=ld-linux-x86-64.so.2; sysroot=/ ;;
    linux-arm64) triple=aarch64-unknown-linux-gnu; loader=ld-linux-aarch64.so.1; sysroot=/usr/aarch64-linux-gnu ;;
    *) echo "unsupported target $rid; this script builds linux-x64, linux-arm64 and wasi-wasm kits" >&2; exit 1 ;;
esac
host=$(uname -m)
native=false
if [[ $rid == linux-x64 && $host == x86_64 || $rid == linux-arm64 && $host == aarch64 ]]; then native=true; fi
target_flags=(--target=$triple)
link_flags=()
cmake_flags=()
if ! $native; then
    target_flags+=(--sysroot=$sysroot)
    link_flags+=(-fuse-ld=lld)
    # CMake can't link test programs for another processor, so it only compiles them.
    cmake_flags+=(-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY -DCMAKE_SYSTEM_NAME=Linux -DCMAKE_SYSTEM_PROCESSOR=${triple%%-*})
fi
work=$repo/build/kit-work/$rid
rm -rf "$work" "$out"
mkdir -p "$work" "$out"

# The runtime, without the test-only checks, and without stack protection or fortified calls,
# which need symbols outside glibc's shared libraries.
cmake -S "$repo" -B "$work/runtime" -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=OFF "${cmake_flags[@]}" \
    -DCMAKE_C_COMPILER="$cc" \
    -DCMAKE_C_FLAGS="${target_flags[*]} -fno-stack-protector -U_FORTIFY_SOURCE" > /dev/null
cmake --build "$work/runtime" --target chimera_runtime > /dev/null
cp "$work/runtime/lib/libchimera_runtime.a" "$out/"
"$cc" "${target_flags[@]}" -c "$repo/runtime/targets/linux/start.S" -o "$out/start.o"
# Helpers LLVM can call for operations the processor lacks, such as 128-bit division, when
# compiler-rt is installed (libclang-rt-20-dev).
builtins=$("$cc" "${target_flags[@]}" --rtlib=compiler-rt -print-libgcc-file-name)
if [[ -f $builtins ]]; then cp "$builtins" "$out/libclang_rt.builtins.a"; fi

glibc_target=${CHIMERA_GLIBC:-2.35}
# stand_in <real library> <soname>: a shared library with the real one's exported symbols, each
# at the newest version it had in glibc $glibc_target, as that glibc's library would have it.
stand_in() {
    local real=$1 name=$2 assembly=$work/$2.s map=$work/$2.map
    readelf --dyn-syms --wide "$real" | awk -v assembly="$assembly" -v map="$map" -v target="$glibc_target" '
        function order(version, parts) {
            if (version !~ /^GLIBC_[0-9]+\.[0-9]+(\.[0-9]+)?$/) { return -1 }
            split(substr(version, 7), parts, ".")
            return parts[1] * 1000000 + parts[2] * 1000 + parts[3]
        }
        BEGIN { limit = order("GLIBC_" target) }
        $1 ~ /^[0-9]+:$/ && $7 != "UND" && $7 != "ABS" && ($5 == "GLOBAL" || $5 == "WEAK") && index($8, "@") > 0 {
            at = index($8, "@"); symbol = substr($8, 1, at - 1); version = substr($8, at + 1); sub(/^@/, "", version)
            rank = order(version)
            if (rank < 0 || rank > limit || (symbol in best && best[symbol] >= rank)) { next }
            best[symbol] = rank; chosen[symbol] = version; kind[symbol] = $4; bound[symbol] = $5; size[symbol] = $3
        }
        END {
            for (symbol in best) {
                binding = bound[symbol] == "WEAK" ? ".weak" : ".globl"
                if (kind[symbol] == "FUNC" || kind[symbol] == "IFUNC") {
                    printf ".text\n%s %s\n.type %s, %%function\n%s:\n.byte 0\n", binding, symbol, symbol, symbol > assembly
                } else if (kind[symbol] == "OBJECT") {
                    printf ".data\n.balign 16\n%s %s\n.type %s, %%object\n.size %s, %d\n%s:\n.zero %d\n", binding, symbol, symbol, symbol, size[symbol], symbol, size[symbol] > assembly
                } else if (kind[symbol] == "TLS") {
                    printf ".section .tbss,\"awT\",%%nobits\n.balign 16\n%s %s\n.type %s, %%tls_object\n.size %s, %d\n%s:\n.zero %d\n", binding, symbol, symbol, symbol, size[symbol], symbol, size[symbol] > assembly
                } else { continue }
                members[chosen[symbol]] = members[chosen[symbol]] "    " symbol ";\n"
            }
            for (version in members) { printf "%s {\n  global:\n%s};\n", version, members[version] > map }
        }'
    "$cc" "${target_flags[@]}" "${link_flags[@]}" -shared -nostdlib -Wl,--version-script="$map" -Wl,-soname,"$name" \
        -o "$out/$name" -x assembler "$assembly"
}
library() { "$cc" "${target_flags[@]}" -print-file-name="$1"; }
stand_in "$(library libc.so.6)" libc.so.6
stand_in "$(library libm.so.6)" libm.so.6
stand_in "$(library $loader)" $loader
glibc=$(readelf --dyn-syms --wide "$(library libc.so.6)" | grep -o 'GLIBC_2\.[0-9]*' | sort -t. -k2 -n | tail -1)
printf 'chi %s\nruntime %s\ntarget %s\nfor glibc %s and later (built with %s)\n' "$version" "$fingerprint" "$rid" "$glibc_target" "$glibc" > "$out/kit.txt"
echo "built the $rid kit in $out"
