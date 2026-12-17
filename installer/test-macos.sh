#!/bin/bash
set -euo pipefail
sw_vers
[[ $(uname -m) == arm64 ]]
mkdir -p diagnostics
(cd "$1" && shasum -a 256 -c SHA256SUMS)
ditto -x -k "$1"/TPGC-*.zip "$RUNNER_TEMP"
app="$RUNNER_TEMP/TPGC.app"
bin="$app/Contents/MacOS"
plutil -lint "$app/Contents/Info.plist"
codesign --verify --deep --strict --verbose=2 "$app"
# Ad hoc builds are not Developer ID releases. Record the trust decision separately.
spctl --assess --type execute -vv "$app" || echo "::warning::Gatekeeper does not trust this test build"
for f in "$bin"/{Tpgc.App,createdump,patchgen/PGeneratorPlusPatchCompanion,argyll/{spotread,ccxxmake,chartread,applycal,oeminst,targen,colprof,profcheck}}; do
  test -x "$f"
  file "$f"
  codesign --verify --strict "$f"
done
for f in "$bin"/*.dylib "$bin"/patchgen/*.dylib; do
  lipo "$f" -verify_arch arm64
  codesign --verify --strict "$f"
  otool -L "$f" >> diagnostics/libraries.log
done
for tool in "$bin"/argyll/*; do
  [[ $tool == *.txt ]] && continue
  "$tool" -? > "diagnostics/$(basename "$tool").log" 2>&1 || true
  grep -i -m1 'usage' "diagnostics/$(basename "$tool").log"
done
open -n "$app" --stdout "$PWD/diagnostics/stdout.log" --stderr "$PWD/diagnostics/stderr.log"
sleep 12
pgrep -x Tpgc.App
pkill -x Tpgc.App
