[CmdletBinding()]
param(
    # PGenerator+ ICC Tools release that supplies the macOS patch generator and the arm64 targen, colprof and profcheck.
    [string] $IccToolsTag = 'v1.4.29',
    # Folder holding rcodesign (https://github.com/indygreg/apple-platform-rs) for Linux x64, used in WSL for ad-hoc signing.
    [string] $RcodesignDirectory,
    [string] $OutputPath
)

# Builds an unsigned-by-Apple TEST package of TPGC for macOS on Apple Silicon: TPGC.app, ad-hoc signed,
# zipped with Unix permissions. Not notarized; macOS asks the user to allow it once.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$dev = Join-Path $env:LOCALAPPDATA 'TPGC-dev'
$build = if ($env:TPGC_BUILD_ROOT) { $env:TPGC_BUILD_ROOT } else { Join-Path $dev 'build' }
$stage = Join-Path $build 'mac-installer'
$version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $OutputPath) { $OutputPath = Join-Path $stage "TPGC-$version-macOS-arm64-TEST.zip" }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
if (-not $RcodesignDirectory) { $RcodesignDirectory = Join-Path $dev 'tools/rcodesign' }
$rcodesign = Get-ChildItem -LiteralPath $RcodesignDirectory -Recurse -Filter rcodesign -File -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $rcodesign) { throw "rcodesign for Linux x64 was not found under $RcodesignDirectory." }

# The official ArgyllCMS macOS build (Intel; Apple Silicon runs it through Rosetta 2) supplies the meter tools.
$argyllVersion = '3.5.0'
$argyllArchiveName = "Argyll_V$($argyllVersion)_osx10.6_x86_64_bin.tgz"
$argyllSha256 = '69FCAB29D555890434E90C91F7A2B86F0A21551F194DD816A8681D0F7E99A01D'

foreach ($folder in 'payload', 'icc', 'app') { Remove-Item -Recurse -Force -LiteralPath (Join-Path $stage $folder) -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force -Path $stage, (Split-Path $OutputPath) | Out-Null
$payload = Join-Path $stage 'payload'
dotnet publish (Join-Path $repo 'src/Tpgc.App/Tpgc.App.csproj') -c Release -r osx-arm64 --self-contained true -o $payload
if ($LASTEXITCODE) { throw 'TPGC publish failed.' }

# The macOS patch generator, checked against the release's own checksum list.
$icc = Join-Path $stage 'icc'
New-Item -ItemType Directory -Force -Path $icc | Out-Null
gh release download $IccToolsTag -R BigShoots/Pgenerator_Plus_ICC_Tools -p 'PGeneratorPlus-ICC-Tools-macOS-arm64.dmg' -p 'SHA256SUMS' -D $icc --clobber
if ($LASTEXITCODE) { throw 'The ICC Tools download failed.' }
$dmg = Join-Path $icc 'PGeneratorPlus-ICC-Tools-macOS-arm64.dmg'
$expected = (Get-Content (Join-Path $icc 'SHA256SUMS') | Where-Object { $_ -match 'macOS-arm64\.dmg$' }) -split '\s+' | Select-Object -First 1
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $dmg).Hash -ne $expected.ToUpperInvariant()) { throw 'The ICC Tools macOS image did not match its checksum.' }

$argyllArchive = Join-Path $stage $argyllArchiveName
if (-not (Test-Path -LiteralPath $argyllArchive -PathType Leaf)) {
    Invoke-WebRequest -UseBasicParsing -Uri "https://www.argyllcms.com/$argyllArchiveName" -OutFile "$argyllArchive.download"
    Move-Item -Force -LiteralPath "$argyllArchive.download" -Destination $argyllArchive
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $argyllArchive).Hash -ne $argyllSha256) { throw "Use the official ArgyllCMS $argyllVersion macOS archive." }

# An .icns holding the 256 px app icon as PNG data ('ic08').
$png = [IO.File]::ReadAllBytes((Join-Path $repo 'img/tpgc_app_icon.png'))
$icns = [IO.MemoryStream]::new()
$writeBig = { param([uint32] $n) $b = [BitConverter]::GetBytes($n); [Array]::Reverse($b); $icns.Write($b, 0, 4) }
$icns.Write([Text.Encoding]::ASCII.GetBytes('icns'), 0, 4); & $writeBig ([uint32](16 + $png.Length))
$icns.Write([Text.Encoding]::ASCII.GetBytes('ic08'), 0, 4); & $writeBig ([uint32](8 + $png.Length))
$icns.Write($png, 0, $png.Length)
[IO.File]::WriteAllBytes((Join-Path $stage 'tpgc.icns'), $icns.ToArray())

$plist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>TPGC</string>
  <key>CFBundleDisplayName</key><string>TPGC</string>
  <key>CFBundleIdentifier</key><string>io.github.bigshoots.tpgc</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>Tpgc.App</string>
  <key>CFBundleIconFile</key><string>tpgc.icns</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.photography</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
"@
[IO.File]::WriteAllText((Join-Path $stage 'Info.plist'), ($plist -replace "`r", ''), [Text.UTF8Encoding]::new($false))

# Assembled on a Linux file system in WSL so the bundle keeps Unix permissions; zipped with them.
$wslStage = (wsl.exe --cd /tmp --exec wslpath -u "$stage").Trim()
$wslOut = (wsl.exe --cd /tmp --exec wslpath -u "$OutputPath").Trim()
$wslSign = (wsl.exe --cd /tmp --exec wslpath -u "$($rcodesign.FullName)").Trim()
$script = @'
set -eu
S="$1"; OUT="$2"; SIGN="$3"; ARGYLL_TGZ="$4"
W=$(mktemp -d)
trap 'rm -rf "$W"' EXIT
command -v 7z >/dev/null || { apt-get update -qq; apt-get install -y -qq p7zip-full; }
7z x -y -o"$W/dmg" "$S/icc/PGeneratorPlus-ICC-Tools-macOS-arm64.dmg" >/dev/null 2>&1
X="$W/dmg/PGenerator+ ICC Tools"
mkdir -p "$W/argyll" && tar xzf "$ARGYLL_TGZ" -C "$W/argyll"
A=$(ls -d "$W"/argyll/Argyll_V*)
APP="$W/out/TPGC.app"
M="$APP/Contents/MacOS"
mkdir -p "$M/argyll" "$M/patchgen" "$APP/Contents/Resources"
cp -R "$S/payload/." "$M/"
cp "$S/Info.plist" "$APP/Contents/Info.plist"
cp "$S/tpgc.icns" "$APP/Contents/Resources/tpgc.icns"
for t in spotread ccxxmake oeminst chartread applycal; do cp "$A/bin/$t" "$M/argyll/"; done
cp "$A/License.txt" "$M/argyll/License.txt"
# targen, colprof and profcheck from the ICC Tools: the same ArgyllCMS fork as the Windows and Linux packages, built for arm64.
for t in targen colprof profcheck; do cp "$X/$t" "$M/argyll/"; done
cp "$X/PGenPatchCompanion" "$M/patchgen/PGeneratorPlusPatchCompanion"
cp "$X/libSDL3.0.dylib" "$X/SDL3-LICENSE.txt" "$X/DejaVu-LICENSE.txt" "$X/ArgyllCMS-LICENSE.txt" "$M/patchgen/"
find "$APP" -type d -exec chmod 755 {} +
find "$APP" -type f -exec chmod 644 {} +
chmod 755 "$M/Tpgc.App" "$M/createdump" "$M/patchgen/PGeneratorPlusPatchCompanion" "$M"/argyll/*
chmod 644 "$M/argyll/License.txt"
# Ad-hoc signature: Apple Silicon refuses to run unsigned arm64 code. No Developer ID, no notarization.
# rcodesign reports progress on stderr, which Windows PowerShell treats as an error: keep it in a log.
"$SIGN" sign "$APP" >"$W/sign.log" 2>&1 || { cat "$W/sign.log"; exit 1; }
grep -iE 'warn|error' "$W/sign.log" | sort -u | head -20 || true
rm -f "$OUT"
cd "$W/out"
python3 - "$OUT" <<'PY'
import os, sys, zipfile
out = sys.argv[1]
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
    for root, dirs, files in os.walk('TPGC.app'):
        dirs.sort()
        for name in sorted(dirs):
            path = os.path.join(root, name)
            info = zipfile.ZipInfo(path + '/')
            info.external_attr = (0o40755 << 16) | 0x10
            z.writestr(info, b'')
        for name in sorted(files):
            path = os.path.join(root, name)
            info = zipfile.ZipInfo.from_file(path)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = (os.stat(path).st_mode & 0xFFFF) << 16
            with open(path, 'rb') as f:
                z.writestr(info, f.read())
PY
'@
$assemble = Join-Path $stage 'assemble.sh'
[IO.File]::WriteAllText($assemble, ($script -replace "`r", ''), [Text.UTF8Encoding]::new($false))
$wslArgyll = (wsl.exe --cd /tmp --exec wslpath -u "$argyllArchive").Trim()
wsl.exe --cd /tmp --exec bash "$wslStage/assemble.sh" $wslStage $wslOut $wslSign $wslArgyll
if ($LASTEXITCODE -or -not (Test-Path -LiteralPath $OutputPath -PathType Leaf)) { throw 'macOS package build failed.' }
Get-Item -LiteralPath $OutputPath
