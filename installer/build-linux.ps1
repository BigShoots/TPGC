[CmdletBinding()]
param(
    # Folder (inside WSL) holding the Linux ArgyllCMS tools from native/argyll/build-linux.sh.
    [string] $WslArgyllOut = '/root/argyll-linux/out',
    # Folder (inside WSL) holding libSDL3.so.0 from native/patchgen/build-sdl3-linux.sh: the ICC Tools copy needs glibc 2.43.
    [string] $WslSdlOut = '/root/sdl3-linux/out',
    # Folder (inside WSL) holding the SDL3 headers that belong to that library.
    [string] $WslSdlInclude = '/root/sdl3-linux/SDL3-3.4.14/include',
    # PGenerator+ ICC Tools release that supplies the launcher and font licence.
    [string] $IccToolsTag = 'v1.4.29',
    [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$dev = Join-Path $env:LOCALAPPDATA 'TPGC-dev'
$build = if ($env:TPGC_BUILD_ROOT) { $env:TPGC_BUILD_ROOT } else { Join-Path $dev 'build' }
$stage = Join-Path $build 'linux-installer'
$version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $OutputPath) { $OutputPath = Join-Path $stage "TPGC-$version-linux-x64.tar.gz" }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)

Remove-Item -Recurse -Force -LiteralPath $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $stage, (Split-Path $OutputPath) | Out-Null
$payload = Join-Path $stage 'payload'
dotnet publish (Join-Path $repo 'src/Tpgc.App/Tpgc.App.csproj') -c Release -r linux-x64 --self-contained true -o $payload
if ($LASTEXITCODE) { throw 'TPGC publish failed.' }
& (Join-Path $PSScriptRoot 'check-paths.ps1') $payload

# The launcher of the Linux patch generator, checked against the release's own checksum list.
$icc = Join-Path $stage 'icc'
New-Item -ItemType Directory -Force -Path $icc | Out-Null
gh release download $IccToolsTag -R BigShoots/Pgenerator_Plus_ICC_Tools -p 'PGeneratorPlus-ICC-Tools-Linux-x64.zip' -p 'SHA256SUMS' -D $icc --clobber
if ($LASTEXITCODE) { throw 'The ICC Tools download failed.' }
$zip = Join-Path $icc 'PGeneratorPlus-ICC-Tools-Linux-x64.zip'
$expected = (Get-Content (Join-Path $icc 'SHA256SUMS') | Where-Object { $_ -match 'Linux-x64\.zip$' }) -split '\s+' | Select-Object -First 1
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash -ne $expected.ToUpperInvariant()) { throw 'The ICC Tools Linux archive did not match its checksum.' }
Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $icc 'x') -Force

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'linux') -Destination (Join-Path $stage 'linux') -Recurse
# WSL may not see the drive the repository is on, so the patch generator's build files go along.
$native = Join-Path $stage 'tpgc'
New-Item -ItemType Directory -Force -Path (Join-Path $native 'native'), (Join-Path $native 'img') | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'native/patchgen') -Destination (Join-Path $native 'native') -Recurse
Copy-Item -LiteralPath (Join-Path $repo 'img/tpgc_app_icon.ico') -Destination (Join-Path $native 'img')
Copy-Item -LiteralPath (Join-Path $repo 'img/tpgc_app_icon.png') -Destination (Join-Path $stage 'tpgc.png')

# Assembled in WSL so the archive keeps Unix permissions and line endings.
$wslStage = (wsl.exe --cd /tmp --exec wslpath -u "$stage").Trim()
$wslOut = (wsl.exe --cd /tmp --exec wslpath -u "$OutputPath").Trim()
$script = @'
set -eu
S="$1"; ARGYLL="$2"; OUT="$3"; NAME="$4"; SDL="$5"; INCLUDE="$6"
# Assembled on a Linux file system: a Windows drive in WSL reports every file as mode 777.
W=$(mktemp -d)
trap 'rm -rf "$W"' EXIT
T="$W/$NAME"
mkdir -p "$T/app/argyll" "$T/app/patchgen"
cp -R "$S/payload/." "$T/app/"
cp "$ARGYLL"/* "$T/app/argyll/"
X="$S/icc/x"
cp "$X/DejaVu-LICENSE.txt" "$T/app/patchgen/"
cp "$SDL/libSDL3.so.0" "$SDL/SDL3-LICENSE.txt" "$T/app/patchgen/"
bash "$S/tpgc/native/patchgen/build-unix.sh" "$INCLUDE" "$T/app/patchgen/libSDL3.so.0" "$T/app/patchgen/PGenPatchCompanion.bin"
grep -q "escapes=%d" "$T/app/patchgen/PGenPatchCompanion.bin"
cp "$X/PGenPatchCompanion" "$T/app/patchgen/PGeneratorPlusPatchCompanion"
cp "$S/tpgc.png" "$T/app/tpgc.png"
for f in install.sh uninstall.sh; do tr -d '\r' < "$S/linux/$f" > "$T/$f"; done
find "$T" -type d -exec chmod 755 {} +
find "$T" -type f -exec chmod 644 {} +
chmod 755 "$T/install.sh" "$T/uninstall.sh" "$T/app/Tpgc.App" "$T/app/createdump" "$T/app/patchgen/PGeneratorPlusPatchCompanion" "$T/app/patchgen/PGenPatchCompanion.bin" "$T"/app/argyll/*
chmod 644 "$T/app/argyll/55-Argyll.rules" "$T/app/argyll/License.txt"
tar -C "$W" --owner=0 --group=0 -czf "$OUT" "$NAME"
'@
# Written without a byte-order mark: piping text into wsl.exe adds one that bash cannot run.
$assemble = Join-Path $stage 'assemble.sh'
[IO.File]::WriteAllText($assemble, ($script -replace "`r", ''), [Text.UTF8Encoding]::new($false))
wsl.exe --cd /tmp --exec bash "$wslStage/assemble.sh" $wslStage $WslArgyllOut $wslOut "TPGC-$version-linux-x64" $WslSdlOut $WslSdlInclude
if ($LASTEXITCODE -or -not (Test-Path -LiteralPath $OutputPath -PathType Leaf)) { throw 'Linux package build failed.' }
Get-Item -LiteralPath $OutputPath
