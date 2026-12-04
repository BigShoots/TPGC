#!/bin/bash
# Cross-build the custom ArgyllCMS fork for Windows x64 (run on Debian/Ubuntu,
# e.g. inside WSL). This follows the ICC Tools build-windows workflow and
# extends it from targen/colprof/profcheck to the instrument tools.
#
# dispcal is left out: its web-display code needs a header whose name differs
# in case under a cross compiler, and TPGC does not use it.
#
# Usage: build-windows.sh [work dir] [output dir]
set -euo pipefail
WORK=${1:-/root/argyll-win}
OUT=${2:-$WORK/out}
REPO=https://github.com/BigShoots/ArgyllCMS_ICC4.4.git
BRANCH=feature/icc44-cicp
COMMIT=${ARGYLL_COMMIT:-38275c362db62cdd5d3d113bc5017ed93a0bc77a}

command -v jam >/dev/null || command -v jam.perforce >/dev/null || { apt-get update -qq; apt-get install -y -qq jam; }
command -v x86_64-w64-mingw32-gcc >/dev/null || { apt-get update -qq; apt-get install -y -qq gcc-mingw-w64-x86-64 binutils-mingw-w64-x86-64; }

mkdir -p "$WORK" "$OUT"
if [[ ! -d "$WORK/src/.git" ]]; then git clone -q --branch "$BRANCH" "$REPO" "$WORK/src"; fi
cd "$WORK/src"
git fetch -q origin "$BRANCH"
git checkout -q "$COMMIT"
echo "ArgyllCMS source at $(git rev-parse --short HEAD)"

# The fork carries ARM build products. Never let Jam accept a foreign artifact.
find . -type f \( -name '*.o' -o -name '*.a' -o -name '*.obj' -o -name '*.lib' \) -delete

# Jambase selects MinGW by looking for this Windows-style file name.
STUB=$WORK/mingw-stub
mkdir -p "$STUB/bin" "$STUB/include"
ln -sf "$(command -v x86_64-w64-mingw32-gcc)" "$STUB/bin/x86_64-w64-mingw32-gcc.exe"

# Windows header names are case-insensitive on Windows; the cross compiler's are
# lower case. Alias the ones the sources spell differently.
INC=$(dirname "$(x86_64-w64-mingw32-gcc -print-file-name=include/../../../../x86_64-w64-mingw32/include/windows.h)")
[[ -f "$INC/windows.h" ]] || INC=/usr/x86_64-w64-mingw32/include
for header in Ipifcons.h Iphlpapi.h Winsock2.h Windows.h Ws2tcpip.h; do
  lower=$(echo "$header" | tr 'A-Z' 'a-z')
  [[ -e "$INC/$header" || ! -e "$INC/$lower" ]] || ln -s "$lower" "$INC/$header"
done

JAM=$(command -v jam || command -v jam.perforce)
TARGETS=${TARGETS:-"<spectro>spotread <spectro>ccxxmake <spectro>oeminst <spectro>chartread <profile>applycal <profile>colprof <profile>profcheck <target>targen"}
# shellcheck disable=SC2086
"$JAM" -q -fJambase -j"$(nproc)" \
  -sUNIX= -sNT=1 -sMINGW="$STUB" -sSLASH=/ \
  -sCP=cp -sMV='mv -f' -sRM='rm -f' -sRMDIR='rm -rf' \
  -sLINK=x86_64-w64-mingw32-gcc \
  $TARGETS

for exe in spectro/spotread.exe spectro/ccxxmake.exe spectro/oeminst.exe spectro/chartread.exe profile/applycal.exe profile/colprof.exe profile/profcheck.exe target/targen.exe; do
  [[ -f "$exe" ]] || { echo "missing $exe"; continue; }
  file "$exe" | grep -q 'PE32+.*x86-64' || { echo "$exe is not a Windows x64 program"; exit 1; }
  cp "$exe" "$OUT/"
done
ls -la "$OUT"
