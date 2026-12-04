# Drives the TPGC window through UI Automation for a development check.
#
#   Drive-App.ps1 -Exe <Tpgc.App.exe> -Steps "select:Calibration","invoke:Connect","wait:2000","shot:C:\out\a.png"
#
# Steps:
#   invoke:<name>   press the button with that name
#   select:<name>   select the list item that contains a text with that name
#   wait:<ms>       pause
#   shot:<path>     save a picture of the window
#   list            print the names of the buttons in the window
# The application is closed at the end unless -KeepOpen is given.
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [string[]]$Steps = @(),
    [string]$DataDir = "",
    [switch]$KeepOpen
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class TpgcWin {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public struct RECT { public int L, T, R, B; }
}
'@
[TpgcWin]::SetProcessDPIAware() | Out-Null

if ($DataDir -ne "") { $env:TPGC_DATA_DIR = $DataDir }
$process = Start-Process $Exe -PassThru
$handle = [IntPtr]::Zero
for ($i = 0; $i -lt 60 -and $handle -eq [IntPtr]::Zero; $i++) {
    Start-Sleep -Milliseconds 250
    $process.Refresh()
    $handle = $process.MainWindowHandle
}
if ($handle -eq [IntPtr]::Zero) { Write-Output "The window did not appear."; exit 1 }
Start-Sleep -Milliseconds 1500
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$tree = [System.Windows.Automation.TreeScope]::Descendants

function Find-Named([string]$name, $type) {
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    if ($null -eq $type) { return $root.FindFirst($tree, $byName) }
    $byType = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    return $root.FindFirst($tree, (New-Object System.Windows.Automation.AndCondition($byName, $byType)))
}

$failed = $false
foreach ($step in $Steps) {
    $kind, $value = $step -split ":", 2
    switch ($kind) {
        "invoke" {
            $button = Find-Named $value ([System.Windows.Automation.ControlType]::Button)
            if ($null -eq $button) { Write-Output "No button named '$value'."; $failed = $true; break }
            if (-not $button.Current.IsEnabled) { Write-Output "Button '$value' is disabled."; $failed = $true; break }
            $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Write-Output "invoked $value"
        }
        "select" {
            $text = Find-Named $value $null
            $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
            $item = $text
            while ($null -ne $item -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) {
                $item = $walker.GetParent($item)
            }
            if ($null -eq $item) { Write-Output "No list item named '$value'."; $failed = $true; break }
            $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Write-Output "selected $value"
        }
        "wait" { Start-Sleep -Milliseconds ([int]$value) }
        "shot" {
            [TpgcWin]::SetForegroundWindow($handle) | Out-Null
            Start-Sleep -Milliseconds 600
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            $bitmap = New-Object System.Drawing.Bitmap ($rect.R - $rect.L), ($rect.B - $rect.T)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            $graphics.CopyFromScreen($rect.L, $rect.T, 0, 0, $bitmap.Size)
            $bitmap.Save($value)
            $graphics.Dispose(); $bitmap.Dispose()
            Write-Output "saved $value"
        }
        "list" {
            $buttons = $root.FindAll($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
            foreach ($b in $buttons) { Write-Output ("button '{0}' enabled={1}" -f $b.Current.Name, $b.Current.IsEnabled) }
        }
        default { Write-Output "Unknown step '$step'."; $failed = $true }
    }
}

if (-not $KeepOpen) {
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(8000)) { $process.Kill() }
}
if ($failed) { exit 1 }
