#!/bin/bash
# Build the custom ArgyllCMS fork for Apple silicon (run on an arm64 Mac with the
# Xcode command line tools). The same tools and commit as build-linux.sh and
# build-windows.sh, so nothing in the Mac package needs Rosetta.
#
# Usage: build-macos.sh [work dir] [output dir]
set -euo pipefail
WORK=${1:-"$PWD/argyll-macos"}
OUT=${2:-$WORK/out}
REPO=https://github.com/BigShoots/ArgyllCMS_ICC4.4.git
BRANCH=feature/icc44-cicp
COMMIT=${ARGYLL_COMMIT:-38275c362db62cdd5d3d113bc5017ed93a0bc77a}
JAM_SHA256=57c3768bd7954ea97600b823018c1d89419f52e0ea385ac10591ad16716dca26
[[ $(uname -sm) == "Darwin arm64" ]]
export MACOSX_DEPLOYMENT_TARGET=14.0

mkdir -p "$WORK" "$OUT"
WORK=$(cd "$WORK" && pwd)
OUT=$(cd "$OUT" && pwd)
if [[ ! -d "$WORK/src/.git" ]]; then git clone -q --branch "$BRANCH" "$REPO" "$WORK/src"; fi
cd "$WORK/src"
git checkout -q "$COMMIT"
echo "ArgyllCMS source at $(git rev-parse --short HEAD)"

# Argyll needs its own patched Jam. It is C of 2008, which clang only takes with these.
if [[ ! -x "$WORK/jam0" ]]; then
  curl -fsSL --retry 3 https://www.argyllcms.com/ajam-2.5.2-1.3.3.tgz -o "$WORK/ajam.tgz"
  echo "$JAM_SHA256  $WORK/ajam.tgz" | shasum -a 256 -c -
  tar xzf "$WORK/ajam.tgz" -C "$WORK"
  make -s -C "$WORK/ajam-2.5.2-1.3.3" jam0 CC=clang \
    CFLAGS="-O2 -w -Wno-error=implicit-function-declaration -Wno-error=implicit-int -Wno-error=int-conversion -Wno-error=incompatible-pointer-types"
  cp "$WORK/ajam-2.5.2-1.3.3/jam0" "$WORK/jam0"
fi

PROGRAMS=(spectro/spotread spectro/ccxxmake spectro/oeminst spectro/chartread profile/applycal profile/colprof profile/profcheck target/targen)
# The fork carries ARM Linux build products. Never let Jam accept a foreign artifact.
find . -type f \( -name '*.o' -o -name '*.a' -o -name '*.obj' -o -name '*.lib' \) -delete
rm -f "${PROGRAMS[@]}" gamut/GenRMGam imdi/cctiff imdi/greytiff render/timage tiff/mkg3states
# Jambase reads these to pick host flags; bash does not export them.
export OSTYPE MACHTYPE HOSTTYPE
targets=()
for p in "${PROGRAMS[@]}"; do targets+=("<${p%/*}>${p#*/}"); done
"$WORK/jam0" -q -fJambase -j"$(sysctl -n hw.ncpu)" "${targets[@]}"

for p in "${PROGRAMS[@]}"; do
  lipo "$p" -verify_arch arm64
  # Only libraries that every Mac has.
  if otool -L "$p" | tail -n +2 | grep -vE '^\s*(/usr/lib/|/System/Library/)'; then echo "$p needs a library that is not part of macOS"; exit 1; fi
  install -m 755 "$p" "$OUT/"
done
install -m 644 License.txt "$OUT/License.txt"
ls -la "$OUT"
