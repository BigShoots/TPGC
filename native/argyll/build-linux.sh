#!/bin/bash
# Build the custom ArgyllCMS fork for Linux x64 (run on Debian/Ubuntu, e.g. inside
# WSL). The same tools and commit as build-windows.sh, built natively.
#
# Usage: build-linux.sh [work dir] [output dir]
set -euo pipefail
WORK=${1:-/root/argyll-linux}
OUT=${2:-$WORK/out}
REPO=https://github.com/BigShoots/ArgyllCMS_ICC4.4.git
BRANCH=feature/icc44-cicp
COMMIT=${ARGYLL_COMMIT:-38275c362db62cdd5d3d113bc5017ed93a0bc77a}

need=()
command -v jam >/dev/null || command -v jam.perforce >/dev/null || need+=(jam)
command -v gcc >/dev/null || need+=(gcc)
# spotread and the other instrument tools link the X11 display test window code.
for pkg in libx11-dev libxext-dev libxxf86vm-dev libxinerama-dev libxrandr-dev libxss-dev; do
  dpkg -s "$pkg" >/dev/null 2>&1 || need+=("$pkg")
done
if ((${#need[@]})); then apt-get update -qq; apt-get install -y -qq "${need[@]}"; fi

mkdir -p "$WORK" "$OUT"
if [[ ! -d "$WORK/src/.git" ]]; then git clone -q --branch "$BRANCH" "$REPO" "$WORK/src"; fi
cd "$WORK/src"
git fetch -q origin "$BRANCH"
git checkout -q "$COMMIT"
echo "ArgyllCMS source at $(git rev-parse --short HEAD)"

# The fork carries ARM build products. Never let Jam accept a foreign artifact.
find . -type f \( -name '*.o' -o -name '*.a' -o -name '*.obj' -o -name '*.lib' \) -delete

JAM=$(command -v jam || command -v jam.perforce)
TARGETS=${TARGETS:-"<spectro>spotread <spectro>ccxxmake <spectro>oeminst <spectro>chartread <profile>applycal <profile>colprof <profile>profcheck <target>targen"}
# shellcheck disable=SC2086
"$JAM" -q -fJambase -j"$(nproc)" $TARGETS

for exe in spectro/spotread spectro/ccxxmake spectro/oeminst spectro/chartread profile/applycal profile/colprof profile/profcheck target/targen; do
  [[ -f "$exe" ]] || { echo "missing $exe"; exit 1; }
  file "$exe" | grep -q 'ELF 64-bit.*x86-64' || { echo "$exe is not a Linux x64 program"; exit 1; }
  install -m 755 "$exe" "$OUT/"
done
# Lets the instruments be opened without root (installed by the TPGC installer).
install -m 644 usb/55-Argyll.rules "$OUT/"
cp License.txt "$OUT/License.txt" 2>/dev/null || cp "$(ls License*.txt | head -1)" "$OUT/License.txt"
ls -la "$OUT"
