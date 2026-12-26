[CmdletBinding()]
param(
    [string] $ArgyllRuntime,
    [string] $PatchGeneratorRuntime,
    [string] $ArgyllArchive,
    [string] $OutputPath,
    [string] $WslMakensis,
    [string] $WslNsisPath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$dev = Join-Path $env:LOCALAPPDATA 'TPGC-dev'
$build = if ($env:TPGC_BUILD_ROOT) { $env:TPGC_BUILD_ROOT } else { Join-Path $dev 'build' }
$setupDirectory = Join-Path $build 'installer'

if (-not $ArgyllRuntime) { $ArgyllRuntime = Join-Path $dev 'argyll' }
if (-not $PatchGeneratorRuntime) {
    $PatchGeneratorRuntime = Join-Path $build 'bin/Tpgc.App/Release/net10.0/patchgen'
}
if (-not $OutputPath) { $OutputPath = Join-Path $setupDirectory 'TPGC-Setup-x64.exe' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$projectVersion = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version

$requiredFiles = @(
    (Join-Path $ArgyllRuntime 'spotread.exe'),
    (Join-Path $ArgyllRuntime 'ccxxmake.exe'),
    (Join-Path $PatchGeneratorRuntime 'PGeneratorPlusPatchCompanion.exe'),
    (Join-Path $PatchGeneratorRuntime 'PGenProfileLoader.exe'),
    (Join-Path $PatchGeneratorRuntime 'SDL3.dll')
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing bundled runtime file: $file" }
}

$nativeCompiler = Get-Command makensis.exe -ErrorAction SilentlyContinue
if (-not $nativeCompiler -and -not $WslMakensis) { throw 'Install NSIS or pass -WslMakensis and -WslNsisPath.' }

$argyllVersion = '3.5.0'
$argyllSha256 = 'C80F78BA30E715079A00A14C2E7C9F533C58E6C8FDBC27F2D32B3D7813F9D132'
$officialDirectory = Join-Path $setupDirectory "Argyll_V$argyllVersion"
$payload = Join-Path $setupDirectory 'payload'
New-Item -ItemType Directory -Force -Path $setupDirectory,(Split-Path $OutputPath) | Out-Null
if (-not $ArgyllArchive) {
    $ArgyllArchive = Join-Path $setupDirectory "Argyll_V$($argyllVersion)_win64_exe.zip"
    if (-not (Test-Path -LiteralPath $ArgyllArchive -PathType Leaf)) {
        $download = "$ArgyllArchive.download"
        Invoke-WebRequest -UseBasicParsing -Uri "https://www.argyllcms.com/Argyll_V$($argyllVersion)_win64_exe.zip" -OutFile $download
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $download).Hash -ne $argyllSha256) {
            throw 'The ArgyllCMS download did not match the expected release checksum.'
        }
        Move-Item -LiteralPath $download -Destination $ArgyllArchive
    }
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $ArgyllArchive).Hash -ne $argyllSha256) {
    throw 'Use the official ArgyllCMS 3.5.0 Windows x64 archive.'
}
Expand-Archive -LiteralPath $ArgyllArchive -DestinationPath $setupDirectory -Force
$usb = Join-Path $officialDirectory 'usb'
$driver = Join-Path $usb 'bin/amd64/libusb0.sys'
if ((Get-AuthenticodeSignature -LiteralPath $driver).Status -ne 'Valid') {
    throw 'Windows did not validate the signature on the AMD64 Argyll USB driver.'
}

dotnet publish (Join-Path $repo 'src/Tpgc.App/Tpgc.App.csproj') -c Release -r win-x64 --self-contained true -o $payload
if ($LASTEXITCODE) { throw 'TPGC publish failed.' }
& (Join-Path $PSScriptRoot 'check-paths.ps1') $payload
$argyllDest = Join-Path $payload 'argyll'
$patchgenDest = Join-Path $payload 'patchgen'
New-Item -ItemType Directory -Force -Path $argyllDest,$patchgenDest | Out-Null
Get-ChildItem -LiteralPath $ArgyllRuntime | Where-Object Name -ne 'usb' |
    Copy-Item -Destination $argyllDest -Recurse -Force
Get-ChildItem -LiteralPath $PatchGeneratorRuntime |
    Copy-Item -Destination $patchgenDest -Recurse -Force
Copy-Item -LiteralPath $usb -Destination $argyllDest -Recurse -Force
Copy-Item -LiteralPath (Join-Path $officialDirectory 'License.txt') -Destination (Join-Path $argyllDest 'License.txt') -Force

$nsi = Join-Path $PSScriptRoot 'TPGC.nsi'
$env:TPGC_SETUP_VERSION = $projectVersion
if ($WslMakensis) {
    $env:TPGC_SETUP_EXE = (wsl.exe --cd /tmp --exec wslpath -u "$OutputPath").Trim()
    $env:TPGC_SETUP_PAYLOAD = (wsl.exe --cd /tmp --exec wslpath -u "$payload").Trim()
    # WSL cannot translate a source checkout on a mapped network drive.
    $stagedNsi = Join-Path $setupDirectory 'TPGC.nsi'
    Copy-Item -LiteralPath $nsi -Destination $stagedNsi -Force
    $linuxNsi = (wsl.exe --cd /tmp --exec wslpath -u "$stagedNsi").Trim()
    $env:WSLENV = (@($env:WSLENV, 'TPGC_SETUP_EXE', 'TPGC_SETUP_PAYLOAD', 'TPGC_SETUP_VERSION') | Where-Object { $_ }) -join ':'
    if ($WslNsisPath) {
        wsl.exe --cd /tmp --exec env "NSISDIR=$WslNsisPath" "$WslMakensis" -V2 "$linuxNsi"
    } else {
        wsl.exe --cd /tmp --exec "$WslMakensis" -V2 "$linuxNsi"
    }
} else {
    $env:TPGC_SETUP_EXE = $OutputPath
    $env:TPGC_SETUP_PAYLOAD = $payload
    & $nativeCompiler.Source /V2 $nsi
}
if ($LASTEXITCODE -or -not (Test-Path -LiteralPath $OutputPath -PathType Leaf)) { throw 'Installer build failed.' }
Get-Item -LiteralPath $OutputPath
