#!/usr/bin/env bash
# Prepares selfhost/chi/llvm, so that the compiler in Chimera can link LLVM's C library: a link named libLLVM-C to LLVM 20's
# shared library, whose path is the argument or CHIMERA_LLVM_LIBRARY.
set -euo pipefail
library="${1:-${CHIMERA_LLVM_LIBRARY:?pass the path of LLVM 20\'s shared library}}"
folder="$(cd "$(dirname "$0")" && pwd)/llvm"
mkdir -p "$folder"
case "$library" in *.dylib*) extension=dylib ;; *) extension=so ;; esac
ln -sf "$(cd "$(dirname "$library")" && pwd)/$(basename "$library")" "$folder/libLLVM-C.$extension"
