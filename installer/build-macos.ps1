[CmdletBinding()]
param(
    # Defaults to the workflow for the current commit. Use an explicit run for a published build.
    [long] $RunId,
    [string] $OutputPath
)

# Fetch the native Mac package only after both macOS test jobs have passed.
$ErrorActionPreference = 'Stop'
$repo = 'BigShoots/TPGC'
if (!$RunId) {
    $sha = git -C (Split-Path $PSScriptRoot) rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot determine the current commit.' }
    $RunId = gh run list -R $repo --workflow macos.yml --commit $sha --limit 1 --json databaseId --jq '.[0].databaseId'
    if (!$RunId) { throw "No macOS package run for $sha. Push main or run the macOS package workflow first." }
}

$run = gh api "repos/$repo/actions/runs/$RunId" | ConvertFrom-Json
if ($run.path -ne '.github/workflows/macos.yml' -or $run.conclusion -ne 'success') {
    throw "Run $RunId must be a successful macOS package workflow."
}
$stage = New-Item -Type Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
try {
    gh run download $RunId -R $repo -n macOS-arm64 -D $stage.FullName
    if ($LASTEXITCODE) { throw 'Could not download the macOS package.' }
    $zip = Get-ChildItem -LiteralPath $stage.FullName -Filter 'TPGC-*-macOS-arm64-TEST.zip' -File
    $expected = (Get-Content (Join-Path $stage.FullName 'SHA256SUMS') -Raw).Trim()
    if (@($zip).Count -ne 1 -or $expected -ne "$((Get-FileHash $zip.FullName).Hash)  $($zip.Name)") {
        throw 'The Mac package failed checksum verification.'
    }
    if (!$OutputPath) {
        $build = if ($env:TPGC_BUILD_ROOT) { $env:TPGC_BUILD_ROOT } else { Join-Path $env:LOCALAPPDATA 'TPGC-dev/build' }
        $OutputPath = Join-Path $build "mac-installer/$($zip.Name)"
    }
    $OutputPath = [IO.Path]::GetFullPath($OutputPath)
    New-Item -ItemType Directory -Force -Path (Split-Path $OutputPath) | Out-Null
    Copy-Item -LiteralPath $zip.FullName -Destination $OutputPath -Force
    Get-Item -LiteralPath $OutputPath
} finally {
    Get-ChildItem -LiteralPath $stage.FullName -File | Remove-Item -Force
    Remove-Item -LiteralPath $stage.FullName -Force
}
