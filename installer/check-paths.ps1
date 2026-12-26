# Stops a release whose files name a user folder of the PC that built them.
# Avalonia writes the build folder into Tpgc.App.dll after compiling, where PathMap has no effect:
# set TPGC_BUILD_ROOT to a folder outside C:\Users, such as C:\TPGC-build.
param([Parameter(Mandatory)][string] $Payload)

$found = foreach ($file in Get-ChildItem -LiteralPath $Payload -Recurse -File -Filter 'Tpgc*') {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    foreach ($encoding in [Text.Encoding]::ASCII, [Text.Encoding]::Unicode) {
        if ($encoding.GetString($bytes).IndexOf($env:USERPROFILE, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $file.Name; break }
    }
}
# Without its files, a display type's Auto profile measures uncorrected.
$profiles = Join-Path $Payload 'argyll/ccss'
foreach ($name in 'WRGB_OLED_LG', 'QD-OLED_Generic', 'AMOLED_Generic', 'WLEDFamily_07Feb11', 'RGBLEDFamily_07Feb11', 'PlasmaFamily_20Jul12', 'CRT') {
    if (-not (Test-Path -LiteralPath (Join-Path $profiles "$name.ccss") -PathType Leaf)) { throw "The package has no $name meter profile." }
}
if ($found) { throw "These files name a user folder: $($found -join ', '). Set TPGC_BUILD_ROOT to a folder outside C:\Users and build again." }
