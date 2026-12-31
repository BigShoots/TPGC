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
  # Nothing in the package may need Rosetta.
  lipo "$f" -verify_arch arm64
  codesign --verify --strict "$f"
done
# The patch generator is the TPGC build: Esc in its window stops the measurement.
grep -q 'escapes=%d' "$resources/patchgen/PGeneratorPlusPatchCompanion"
otool -L "$resources/patchgen/PGeneratorPlusPatchCompanion" | grep -q '@loader_path/libSDL3'
for f in "$bin"/*.dylib "$resources"/patchgen/*.dylib; do
  lipo "$f" -verify_arch arm64
  codesign --verify --strict "$f"
  otool -L "$f" >> diagnostics/libraries.log
done
for name in WRGB_OLED_LG QD-OLED_Generic WLEDFamily_07Feb11 PlasmaFamily_20Jul12 CRT; do
  grep -q '^CCSS' "$resources/argyll/ccss/$name.ccss"
done
for model in 42C6 55G6; do
  profiles=("$resources"/argyll/ccss/LG_"$model"_*.ccss)
  test -s "${profiles[0]}"
  grep -q '^CCSS' "${profiles[0]}"
done
for tool in "$resources"/argyll/*; do
  [[ -d $tool ]] && continue
  [[ $tool == *.txt ]] && continue
  "$tool" -? > "diagnostics/$(basename "$tool").log" 2>&1 || true
  grep -i -m1 'usage' "diagnostics/$(basename "$tool").log" || { head "diagnostics/$(basename "$tool").log"; exit 1; }
done
# Exercise the packaged detector with real spotread, then a known Mac listing.
"$bin/Tpgc.App" --list-meters
fixture=$(mktemp -d)
cat > "$fixture/spotread" <<'SH'
#!/bin/sh
[ "$1" = "-?" ] || exit 1
cat >&2 <<'PORTS'
    1 = '/dev/cu.Bluetooth-Incoming-Port'
    2 = 'hid0: (X-Rite i1 DisplayPro, ColorMunki Display)'
    3 = 'usb12: (X-Rite i1 Pro 2)'
PORTS
exit 1
SH
chmod +x "$fixture/spotread"
TPGC_ARGYLL_DIR="$fixture" "$bin/Tpgc.App" --list-meters > diagnostics/meters.log
grep -Fx 'Meters found: 2' diagnostics/meters.log
grep -Fx '2: X-Rite i1 DisplayPro, ColorMunki Display' diagnostics/meters.log
grep -Fx '3: X-Rite i1 Pro 2' diagnostics/meters.log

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
# The menu bar shows the app's own name. Runners may block this query, so it only reports.
menu=$(osascript -e "tell application \"System Events\" to get name of menu bar item 2 of menu bar 1 of (first process whose unix id is $pid)" 2>&1) || true
echo "Application menu: $menu"
[[ $menu == TPGC ]] || echo "::warning::Application menu name not confirmed: $menu"
