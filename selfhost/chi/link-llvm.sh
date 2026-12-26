#!/usr/bin/env bash
# Prepares selfhost/chi/llvm, so that the compiler in Chimera can link LLVM's C library on Linux and macOS: a stand-in
# named libLLVM-C with the functions that src/backend.chi calls, which do nothing. The program then loads the real one by
# that name when it starts. Put LLVM 20's shared library, or a link to it, next to chi as libLLVM-C.so (libLLVM-C.dylib on
# macOS), or in a folder where the system looks for libraries.
set -euo pipefail
clang="${CHIMERA_CLANG:-$(command -v clang-20 || command -v clang)}"
cd "$(dirname "$0")"
mkdir -p llvm
rm -f llvm/libLLVM-C.*
sed -n 's/.*@extern("C", "\([A-Za-z0-9_]*\)").*/void \1(void) {}/p' src/backend.chi > llvm/functions.c
case "$(uname -s)" in
    Darwin) "$clang" -shared llvm/functions.c -o llvm/libLLVM-C.dylib -Wl,-install_name,@rpath/libLLVM-C.dylib ;;
    *) "$clang" -shared -fPIC -nostdlib llvm/functions.c -o llvm/libLLVM-C.so -Wl,-soname,libLLVM-C.so ;;
esac
