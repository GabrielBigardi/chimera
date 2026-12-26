#!/bin/sh
# Installs chi on Linux, or macOS on Apple silicon, from a GitHub release:
#
#     curl -fsSL https://github.com/GabrielBigardi/chimera/releases/latest/download/install.sh | sh
#
# Downloads chi-<os>-<arch>.tar.gz and SHA256SUMS from the release, checks the archive's hash,
# puts chi in $CHIMERA_PREFIX/bin (default ~/.chimera/bin, replacing what was there), adds that
# to PATH in your shell's startup file, and checks that chi can build a program. chi brings its
# own LLVM; linking uses the system's clang (any version) and C library.
#
# Settings: CHIMERA_VERSION (such as 0.4.0; the default is the latest), CHIMERA_PREFIX,
# CHIMERA_ARCHIVE (a chi-<os>-<arch>.tar.gz on disk, to install instead of downloading one) and
# CHIMERA_NO_PATH=1 (don't change startup files).
set -eu

repository=GabrielBigardi/chimera
version=${CHIMERA_VERSION:-}
prefix=${CHIMERA_PREFIX:-$HOME/.chimera}
archive=${CHIMERA_ARCHIVE:-}

fail() { echo "error: $*" >&2; exit 1; }

case "$(uname -s)" in
    Linux) os=linux ;;
    Darwin) os=osx ;;
    *) fail "this installer is for Linux and macOS; on Windows, use install.ps1" ;;
esac
case "$(uname -m)" in
    x86_64 | amd64) arch=x64 ;;
    aarch64 | arm64) arch=arm64 ;;
    *) fail "there's no chi for $(uname -m) processors" ;;
esac
if [ "$os-$arch" = osx-x64 ]; then
    # A terminal under Rosetta reports x86_64 on Apple silicon too.
    [ "$(sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ] || fail "chi doesn't support Intel Macs; it needs a Mac with Apple silicon"
    arch=arm64
fi
name="chi-$os-$arch.tar.gz"
bin="$prefix/bin"
temporary=$(mktemp -d 2>/dev/null || mktemp -d -t chi-install)
trap 'rm -rf "$temporary"' EXIT

download() {
    if command -v curl >/dev/null 2>&1; then curl -fsSL "$1" -o "$2"
    elif command -v wget >/dev/null 2>&1; then wget -q "$1" -O "$2"
    else fail "downloading needs curl or wget"; fi
}

if [ -n "$archive" ]; then
    [ -f "$archive" ] || fail "$archive doesn't exist"
    echo "Installing chi from $archive"
else
    if [ -n "$version" ]; then base="https://github.com/$repository/releases/download/v${version#v}"
    else base="https://github.com/$repository/releases/latest/download"; fi
    echo "Downloading $base/$name"
    archive="$temporary/$name"
    download "$base/$name" "$archive"
    download "$base/SHA256SUMS" "$temporary/SHA256SUMS"
    expected=$(awk -v name="$name" '{ file = $2; sub(/^\*/, "", file) } file == name { print tolower($1) }' "$temporary/SHA256SUMS")
    [ -n "$expected" ] || fail "SHA256SUMS has no entry for $name"
    if command -v sha256sum >/dev/null 2>&1; then actual=$(sha256sum "$archive" | awk '{ print $1 }')
    else actual=$(shasum -a 256 "$archive" | awk '{ print $1 }'); fi
    [ "$actual" = "$expected" ] || fail "$name doesn't match its SHA-256 in SHA256SUMS; the download may be damaged"
fi

mkdir -p "$temporary/bin"
tar -xzf "$archive" -C "$temporary/bin"
[ -x "$temporary/bin/chi" ] || fail "$name has no chi"
mkdir -p "$prefix"
rm -rf "$bin"
mv "$temporary/bin" "$bin"
echo "Installed $("$bin/chi" --version) in $bin"

if [ "${CHIMERA_NO_PATH:-}" != "1" ]; then
    case "${SHELL:-}" in
        */zsh) profile="$HOME/.zshrc" ;;
        */bash) if [ "$os" = osx ]; then profile="$HOME/.bash_profile"; else profile="$HOME/.bashrc"; fi ;;
        *) profile="$HOME/.profile" ;;
    esac
    line="export PATH=\"$bin:\$PATH\""
    if ! grep -qsF "$line" "$profile"; then
        printf '\n# chi, the Chimera compiler\n%s\n' "$line" >> "$profile"
        echo "Added $bin to PATH in $profile; open a new terminal to use chi."
    fi
fi

# Check that programs build, without settings meant for a development copy of chi.
unset CHIMERA_CLANG CHIMERA_LLVM_LIBRARY CHIMERA_RUNTIME_LIBRARY CHIMERA_AR CHIMERA_STD CHIMERA_TARGETS
echo
healthy=1
"$bin/chi" doctor || healthy=0
if [ "$healthy" = 1 ]; then
    printf 'function main() { print("Hello from Chimera!") }\n' > "$temporary/hello.chi"
    if output=$("$bin/chi" run "$temporary/hello.chi" -o "$temporary/hello" 2>&1) && echo "$output" | grep -q "Hello from Chimera!"; then :
    else healthy=0; echo "$output"; fi
fi
echo
if [ "$healthy" = 1 ]; then
    echo "chi works: it built and ran a program."
    # Building for other systems (chi build --target) links with lld, LLVM's linker.
    if ! "$bin/chi" doctor 2>/dev/null | grep -q '^ok      lld'; then
        echo "To build programs for other systems too (chi build --target), install LLVM's linker:"
        if [ "$os" = osx ]; then echo "    brew install lld"
        elif command -v apt-get >/dev/null 2>&1; then echo "    sudo apt-get install lld"
        elif command -v dnf >/dev/null 2>&1; then echo "    sudo dnf install lld"
        elif command -v pacman >/dev/null 2>&1; then echo "    sudo pacman -S lld"
        else echo "    install lld with your package manager"; fi
    fi
else
    echo "chi is installed, but it can't build programs yet. It links with the system's clang and C library:"
    if [ "$os" = osx ]; then echo "    xcode-select --install"
    elif command -v apt-get >/dev/null 2>&1; then echo "    sudo apt-get install clang"
    elif command -v dnf >/dev/null 2>&1; then echo "    sudo dnf install clang"
    elif command -v pacman >/dev/null 2>&1; then echo "    sudo pacman -S clang"
    else echo "    install clang with your package manager"; fi
    echo "Then run chi doctor again."
fi
