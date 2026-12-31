#!/usr/bin/env bash
# Builds the TPGC patch generator for this Mac or Linux computer.
# Usage: build-unix.sh <SDL3 include folder> <SDL3 library file> <output file> [ICC Tools source]
# Without a source folder it fetches the pinned ICC Tools commit.
set -euo pipefail
ICC_TOOLS_COMMIT=9046c2d8adcbed8e471a64a17b7691c99a153cdb
script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
include=$(cd "$1" && pwd)
library=$(cd "$(dirname "$2")" && pwd)/$(basename "$2")
mkdir -p "$(dirname "$3")"
out=$(cd "$(dirname "$3")" && pwd)/$(basename "$3")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
if [[ $# -gt 3 ]]; then
    source=$4
else
    source="$work/icc"
    git init -q "$source"
    git -C "$source" fetch -q --depth 1 https://github.com/BigShoots/Pgenerator_Plus_ICC_Tools.git "$ICC_TOOLS_COMMIT"
    git -C "$source" checkout -q FETCH_HEAD
fi
mkdir "$work/src"
bash "$script_dir/prepare-source.sh" "$source" "$work/src"
cd "$work/src"
flags=(-O2 -std=gnu11 -Wall -DTPGC_BRANDING -ILinux -ICommon "-I$include" Common/pgen-icc-companion.c)
if [[ $(uname -s) == Darwin ]]; then
    MACOSX_DEPLOYMENT_TARGET=14.0 clang "${flags[@]}" -o "$out" "$library" -lm -lobjc \
        -framework CoreGraphics -framework ColorSync -framework CoreFoundation
    linked=$(otool -L "$out" | awk '/libSDL3/ {print $1; exit}')
    install_name_tool -change "$linked" "@loader_path/$(basename "$library")" "$out"
    codesign --force --sign - "$out"
else
    gcc "${flags[@]}" Common/pgen-color-management-v1-protocol.c -o "$out" "$library" \
        $(pkg-config --cflags --libs wayland-client) -lm -Wl,-rpath,'$ORIGIN'
    strip --strip-unneeded "$out"
fi
