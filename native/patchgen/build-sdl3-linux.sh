#!/bin/bash
# Build libSDL3.so.0 for the Linux package (run on Debian/Ubuntu, e.g. inside WSL).
# The SDL3 in the ICC Tools Linux release needs glibc 2.43, newer than most
# distributions ship; one built here needs only the build system's glibc or older.
#
# Usage: build-sdl3-linux.sh [work dir] [output dir]
set -euo pipefail
WORK=${1:-/root/sdl3-linux}
OUT=${2:-$WORK/out}
VERSION=${SDL_VERSION:-3.4.14}

need=()
for pkg in cmake ninja-build pkg-config libx11-dev libxext-dev libxrandr-dev libxcursor-dev libxi-dev libxss-dev \
           libxfixes-dev libxtst-dev libwayland-dev libxkbcommon-dev wayland-protocols libegl-dev libgl-dev \
           libdrm-dev libgbm-dev libdecor-0-dev; do
  dpkg -s "$pkg" >/dev/null 2>&1 || need+=("$pkg")
done
if ((${#need[@]})); then apt-get update -qq; apt-get install -y -qq "${need[@]}"; fi

mkdir -p "$WORK" "$OUT"
cd "$WORK"
archive=SDL3-$VERSION.tar.gz
[[ -f $archive ]] || curl -fsSL -o "$archive" "https://github.com/libsdl-org/SDL/releases/download/release-$VERSION/$archive"
rm -rf "SDL3-$VERSION" build
tar xzf "$archive"
# Audio, camera and joystick are not used by the patch generator; video backends load their libraries at run time.
cmake -S "SDL3-$VERSION" -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TESTS=OFF \
  -DSDL_AUDIO=OFF -DSDL_CAMERA=OFF -DSDL_JOYSTICK=OFF -DSDL_HAPTIC=OFF -DSDL_HIDAPI=OFF -DSDL_SENSOR=OFF \
  -DSDL_X11=ON -DSDL_WAYLAND=ON -DSDL_KMSDRM=ON -DSDL_OPENGL=ON -DSDL_OPENGLES=ON -DSDL_VULKAN=ON
cmake --build build
cp -L build/libSDL3.so.0 "$OUT/libSDL3.so.0"
cp "SDL3-$VERSION/LICENSE.txt" "$OUT/SDL3-LICENSE.txt"
strip --strip-unneeded "$OUT/libSDL3.so.0"
echo "needs $(objdump -T "$OUT/libSDL3.so.0" | grep -o 'GLIBC_[0-9.]*' | sort -V | tail -1)"
ls -la "$OUT"
