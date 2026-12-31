#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
repo=$PWD
[[ $(uname -sm) == "Darwin arm64" ]]
out=${1:-"$PWD/dist"}
mkdir -p "$out"
out=$(cd "$out" && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
zip="TPGC-$version-macOS-arm64-TEST.zip"
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
app="$stage/TPGC.app"
bin="$app/Contents/MacOS"
mkdir -p "$bin/patchgen" "$bin/argyll" "$app/Contents/Resources"
dotnet publish src/Tpgc.App/Tpgc.App.csproj -c Release -r osx-arm64 --self-contained true -o "$bin" -p:PublishSingleFile=true -p:DebugType=None -p:GenerateDocumentationFile=false -clp:ErrorsOnly
sed "s/@VERSION@/$version/g" installer/Info.plist.in > "$app/Contents/Info.plist"
python3 - img/tpgc_app_icon.png "$app/Contents/Resources/tpgc.icns" <<'PY'
from pathlib import Path
import struct, sys
png = Path(sys.argv[1]).read_bytes()
Path(sys.argv[2]).write_bytes(struct.pack(">4sI4sI", b"icns", len(png)+16, b"ic08", len(png)+8) + png)
PY

cd "$stage"
curl --max-time 120 -fsSL --retry 3 https://github.com/BigShoots/Pgenerator_Plus_ICC_Tools/releases/download/v1.4.29/PGeneratorPlus-ICC-Tools-macOS-arm64.dmg -o icc.dmg
echo "4a3b7563056f57124c7a78e782db765611b43aa94f4c6190a5eea5b2246d23ea  icc.dmg" | shasum -a 256 -c -
bash "$repo/native/argyll/build-macos.sh" "$stage/argyll" "$bin/argyll" > argyll.log 2>&1 || { tail -80 argyll.log; exit 1; }
tail -12 argyll.log
curl --max-time 120 -fsSL --retry 3 https://github.com/libsdl-org/SDL/releases/download/release-3.4.14/SDL3-3.4.14.tar.gz -o sdl.tar.gz
echo "30d4aa2b3037718142b32dffd4e72f917ebb6cc5227150e7bb9c45efb2153aeb  sdl.tar.gz" | shasum -a 256 -c -
tar -xzf sdl.tar.gz SDL3-3.4.14/include
hdiutil attach -readonly -nobrowse -mountpoint "$stage/icc" icc.dmg
trap 'hdiutil detach "$stage/icc" || true' EXIT
tools=$(dirname "$(find icc -type f -name PGenPatchCompanion -print -quit)")
cp "$tools"/{libSDL3.0.dylib,SDL3-LICENSE.txt,DejaVu-LICENSE.txt,ArgyllCMS-LICENSE.txt} "$bin/patchgen/"
hdiutil detach "$stage/icc"
trap 'rm -rf "$stage"' EXIT
bash "$repo/native/patchgen/build-unix.sh" SDL3-3.4.14/include "$bin/patchgen/libSDL3.0.dylib" "$bin/patchgen/PGeneratorPlusPatchCompanion"
chmod 755 "$bin"/argyll/* "$bin/patchgen/PGeneratorPlusPatchCompanion" "$bin/Tpgc.App"
chmod 644 "$bin/argyll/License.txt"

# Sign nested native code first. Apple codesign then seals all managed resources.
sign() {
  # A runner clock adjustment can interrupt codesign. Retry only that error.
  local attempt
  for attempt in 1 2 3; do
    if codesign --force --sign - --timestamp=none "$1" 2>sign.log; then return 0; fi
    cat sign.log >&2
    grep -q 'timestamps differ' sign.log || return 1
    sleep 1
  done
  return 1
}
find "$bin" -type f -print0 | while IFS= read -r -d '' f; do
  if [[ "$f" != "$bin/Tpgc.App" ]] && file -b "$f" | grep -q Mach-O; then
    codesign --verify --strict "$f" 2>/dev/null || sign "$f"
  fi
done
# MacOS is reserved for signed code. Data and helper folders are sealed as resources.
mv "$bin"/{ModeClips,Patterns,argyll,patchgen} "$app/Contents/Resources/"
test -f "$app/Contents/Resources/argyll/spotread"
sign "$app"
codesign --verify --deep --strict "$app"
ditto -c -k --keepParent --norsrc "$app" "$stage/$zip"
mv "$stage/$zip" "$out/"
cd "$out"
shasum -a 256 "$zip" > SHA256SUMS
cat SHA256SUMS
