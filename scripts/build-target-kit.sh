#!/bin/bash
# Builds a Linux target kit: everything chi needs to link programs for that target on any machine
# (chi build --target linux-x64), with no C library of the target installed there.
#
#   scripts/build-target-kit.sh linux-x64 [output directory]
#
# The kit holds the Chimera runtime compiled for the target, the entry point every program starts
# at (runtime/targets/linux/start.S), and stand-ins for glibc's shared libraries. A stand-in has
# the names, versions, types and sizes of the real library's symbols and nothing else, which is
# all a linker needs; programs use the target's real glibc when they run. Programs need a glibc at
# least as new as the default versions of the functions they use, so build release kits on an old
# distribution. Needs clang 20, CMake, Ninja and readelf; linux-arm64 also needs the arm64 glibc
# (libc6-dev-arm64-cross) and lld.
set -euo pipefail
rid=${1:?usage: scripts/build-target-kit.sh linux-x64|linux-arm64 [output directory]}
repo=$(cd "$(dirname "$0")/.." && pwd)
out=${2:-$repo/build/targets/$rid}
cc=${CHIMERA_CLANG:-$(command -v clang-20 || command -v clang)}
case $rid in
    linux-x64) triple=x86_64-unknown-linux-gnu; loader=ld-linux-x86-64.so.2; sysroot=/ ;;
    linux-arm64) triple=aarch64-unknown-linux-gnu; loader=ld-linux-aarch64.so.1; sysroot=/usr/aarch64-linux-gnu ;;
    *) echo "unsupported target $rid; this script builds linux-x64 and linux-arm64 kits" >&2; exit 1 ;;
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

# stand_in <real library> <soname>: a shared library with the real one's exported symbols.
stand_in() {
    local real=$1 name=$2 assembly=$work/$2.s map=$work/$2.map
    readelf --dyn-syms --wide "$real" | awk -v assembly="$assembly" -v map="$map" '
        $1 ~ /^[0-9]+:$/ && $7 != "UND" && $7 != "ABS" && ($5 == "GLOBAL" || $5 == "WEAK") && index($8, "@@") > 0 {
            split($8, parts, "@@"); symbol = parts[1]; version = parts[2]
            if (version ~ /PRIVATE/ || seen[symbol]++) { next }
            binding = $5 == "WEAK" ? ".weak" : ".globl"
            if ($4 == "FUNC" || $4 == "IFUNC") {
                printf ".text\n%s %s\n.type %s, %%function\n%s:\n.byte 0\n", binding, symbol, symbol, symbol > assembly
            } else if ($4 == "OBJECT") {
                printf ".data\n.balign 16\n%s %s\n.type %s, %%object\n.size %s, %d\n%s:\n.zero %d\n", binding, symbol, symbol, symbol, $3, symbol, $3 > assembly
            } else if ($4 == "TLS") {
                printf ".section .tbss,\"awT\",%%nobits\n.balign 16\n%s %s\n.type %s, %%tls_object\n.size %s, %d\n%s:\n.zero %d\n", binding, symbol, symbol, symbol, $3, symbol, $3 > assembly
            } else { next }
            members[version] = members[version] "    " symbol ";\n"
        }
        END { for (version in members) { printf "%s {\n  global:\n%s};\n", version, members[version] > map } }'
    "$cc" "${target_flags[@]}" "${link_flags[@]}" -shared -nostdlib -Wl,--version-script="$map" -Wl,-soname,"$name" \
        -o "$out/$name" -x assembler "$assembly"
}
library() { "$cc" "${target_flags[@]}" -print-file-name="$1"; }
stand_in "$(library libc.so.6)" libc.so.6
stand_in "$(library libm.so.6)" libm.so.6
stand_in "$(library $loader)" $loader
glibc=$(readelf --dyn-syms --wide "$(library libc.so.6)" | grep -o 'GLIBC_2\.[0-9]*' | sort -t. -k2 -n | tail -1)
# chi links a kit only if its runtime has the interface chi generates code for (Toolchain.RuntimeFingerprint).
fingerprint=$(tr -d '\r' < "$repo/runtime/include/chi_runtime.h" | sha256sum | cut -c1-16)
printf 'chi %s\nruntime %s\ntarget %s\nbuilt with %s\n' "$(sed -n 's/.*Version = "\(.*\)";/\1/p' "$repo/compiler/Chimera.Compiler/Toolchain.cs")" \
    "$fingerprint" "$rid" "$glibc" > "$out/kit.txt"
echo "built the $rid kit in $out"
