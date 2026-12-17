#!/bin/bash
set -euo pipefail
sw_vers
[[ $(uname -m) == arm64 ]]
mkdir -p diagnostics
(cd "$1" && shasum -a 256 -c SHA256SUMS)
ditto -x -k "$1"/TPGC-*.zip "$RUNNER_TEMP"
app="$RUNNER_TEMP/TPGC.app"
bin="$app/Contents/MacOS"
resources="$app/Contents/Resources"
test -d "$resources/Patterns/avs"
test -d "$resources/ModeClips"
plutil -lint "$app/Contents/Info.plist"
codesign --verify --deep --strict --verbose=2 "$app"
# Ad hoc builds are not Developer ID releases. Record the trust decision separately.
spctl --assess --type execute -vv "$app" || echo "::warning::Gatekeeper does not trust this test build"
for f in "$bin/Tpgc.App" "$resources"/{patchgen/PGeneratorPlusPatchCompanion,argyll/{spotread,ccxxmake,chartread,applycal,oeminst,targen,colprof,profcheck}}; do
  test -x "$f"
  file "$f"
  codesign --verify --strict "$f"
done
for f in "$bin"/*.dylib "$resources"/patchgen/*.dylib; do
  lipo "$f" -verify_arch arm64
  codesign --verify --strict "$f"
  otool -L "$f" >> diagnostics/libraries.log
done
for tool in "$resources"/argyll/*; do
  [[ $tool == *.txt ]] && continue
  "$tool" -? > "diagnostics/$(basename "$tool").log" 2>&1 || true
  grep -i -m1 'usage' "diagnostics/$(basename "$tool").log" || { head "diagnostics/$(basename "$tool").log"; exit 1; }
done
open -n "$app" --stdout "$PWD/diagnostics/stdout.log" --stderr "$PWD/diagnostics/stderr.log"
sleep 12
pid=$(pgrep -x Tpgc.App)
trap 'kill "$pid" 2>/dev/null || true' EXIT
# A running process alone could be stuck before the main window appears.
swift - "$pid" <<'SWIFT'
import CoreGraphics
import Foundation
let pid = Int(CommandLine.arguments[1])!
let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String:Any]] ?? []
for window in windows where window[kCGWindowOwnerPID as String] as? Int == pid {
    if let bounds = window[kCGWindowBounds as String] as? [String:NSNumber],
       let width = bounds["Width"], let height = bounds["Height"],
       width.intValue >= 800, height.intValue >= 500 {
        print("TPGC window visible at \(width) x \(height)")
        exit(0)
    }
}
print("No visible TPGC main window")
exit(1)
SWIFT
