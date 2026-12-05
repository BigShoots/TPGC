# Drives the TPGC window through UI Automation for a development check.
#
#   Drive-App.ps1 -Exe <Tpgc.App.exe> -Steps "select:Calibration","invoke:Connect","wait:2000","shot:C:\out\a.png"
#
# Steps:
#   invoke:<name>   press the button with that name
#   select:<name>   select the list item or tab that contains a text with that name
#   menu:<a>/<b>    open menu a and invoke its item b (for example menu:Devices/Output Signal...)
#   window:<title>  work in the application window whose title contains this text (window:main for the main window)
#   toggle:<name>   flip the check box with that name, or select the radio button with that name
#   click:<name>[+ctrl|+shift]  left-click the element with that name, holding Ctrl or Shift if asked
#   mouse:<fx>,<fy> move the mouse to that fraction of the window (0..1), to show hover read-outs
#   tap:<fx>,<fy>   left-click at that fraction of the window (0..1)
#   drag:<fx1>,<fy1>,<fx2>,<fy2>  left-drag between two points (fractions of the window)
#   dbl:<fx>,<fy>   double-click there
#   wheel:<fx>,<fy>,<n>  scroll the mouse wheel n notches there (positive is up)
#   wait:<ms>       pause
#   until:<name>:<ms>  wait until the button with that name is enabled
#   type:<name>=<text>  set the text of the edit box with that name (also the edit inside a combo box)
#   keys:<text>     send key strokes (SendKeys syntax) to the current window, for native dialogs
#   text            print every visible text
#   scroll:<pct>    scroll the page to that vertical position
#   shot:<path>     save a picture of the window
#   list            print the names of the buttons in the window
# The application is closed at the end unless -KeepOpen is given.
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [string[]]$Steps = @(),
    [string]$DataDir = "",
    [switch]$KeepOpen
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class TpgcWin {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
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

# Brings the window forward for a real mouse click. Windows only lets the foreground owner hand
# over the foreground, so the script joins that thread's input queue for the moment it asks.
# Returns false when the window is still not in front: the click would land in another program.
function Enter-Foreground {
    $top = [TpgcWin]::GetAncestor($handle, 2)
    if ($top -eq [IntPtr]::Zero) { $top = $handle }
    for ($try = 0; $try -lt 5; $try++) {
        $front = [TpgcWin]::GetForegroundWindow()
        if ($front -eq $top) { return $true }
        $me = [TpgcWin]::GetCurrentThreadId()
        $owner = [TpgcWin]::GetWindowThreadProcessId($front, [IntPtr]::Zero)
        if ($owner -ne 0 -and $owner -ne $me) { [TpgcWin]::AttachThreadInput($me, $owner, $true) | Out-Null }
        [TpgcWin]::BringWindowToTop($top) | Out-Null
        [TpgcWin]::SetForegroundWindow($top) | Out-Null
        if ($owner -ne 0 -and $owner -ne $me) { [TpgcWin]::AttachThreadInput($me, $owner, $false) | Out-Null }
        Start-Sleep -Milliseconds 150
    }
    return [TpgcWin]::GetForegroundWindow() -eq $top
}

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
            while ($null -ne $item -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::TabItem) {
                $item = $walker.GetParent($item)
            }
            if ($null -eq $item) { Write-Output "No list item named '$value'."; $failed = $true; break }
            $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Write-Output "selected $value"
        }
        "choose" {
            # Opens each drop-down in turn and picks the item with this text from the first that has it.
            $boxes = $root.FindAll($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)))
            $done = $false
            foreach ($box in $boxes) {
                if (-not $box.Current.IsEnabled) { continue }
                $expand = $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                $expand.Expand()
                Start-Sleep -Milliseconds 400
                $item = $box.FindFirst($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $value)))
                if ($null -eq $item) {
                    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
                    $item = $desktop.FindFirst($tree, (New-Object System.Windows.Automation.AndCondition(
                        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $value)),
                        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))))
                }
                if ($null -ne $item) {
                    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                    try { $expand.Collapse() } catch {}
                    $done = $true
                    break
                }
                try { $expand.Collapse() } catch {}
            }
            if (-not $done) { Write-Output "No drop-down has an item '$value'."; $failed = $true; break }
            Write-Output "chose $value"
        }
        "menu" {
            $desktop = [System.Windows.Automation.AutomationElement]::RootElement
            $ok = $true
            $parts = $value -split "/"
            for ($p = 0; $p -lt $parts.Count; $p++) {
                $name = $parts[$p]
                $item = $null
                for ($try = 0; $try -lt 10 -and $null -eq $item; $try++) {
                    foreach ($candidate in @($name, ("_" + $name))) {
                        $cond = New-Object System.Windows.Automation.AndCondition(
                            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $candidate)),
                            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)),
                            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)))
                        $item = $desktop.FindFirst($tree, $cond)
                        if ($null -ne $item) { break }
                    }
                    if ($null -eq $item) { Start-Sleep -Milliseconds 200 }
                }
                if ($null -eq $item) { Write-Output "No menu item '$name'."; $ok = $false; break }
                if ($p -lt $parts.Count - 1) {
                    $item.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
                    Start-Sleep -Milliseconds 300
                } else {
                    $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
            }
            if (-not $ok) { $failed = $true; break }
            Start-Sleep -Milliseconds 500
            Write-Output "menu $value"
        }
        "window" {
            if ($value -eq "main") {
                $handle = $process.MainWindowHandle
                $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
                Write-Output "window main"
                break
            }
            $desktop = [System.Windows.Automation.AutomationElement]::RootElement
            $found = $null
            for ($try = 0; $try -lt 25 -and $null -eq $found; $try++) {
                $wins = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)))
                foreach ($w in $wins) { if ($w.Current.Name -like "*$value*") { $found = $w; break } }
                if ($null -eq $found) {
                    # Owned windows can sit under the main window in the automation tree.
                    $main = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
                    $owned = $main.FindAll($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)))
                    foreach ($w in $owned) { if ($w.Current.Name -like "*$value*") { $found = $w; break } }
                }
                if ($null -eq $found) { Start-Sleep -Milliseconds 200 }
            }
            if ($null -eq $found) { Write-Output "No window '$value'."; $failed = $true; break }
            $root = $found
            $handle = [IntPtr]$found.Current.NativeWindowHandle
            Write-Output ("window " + $found.Current.Name)
        }
        "toggle" {
            $box = Find-Named $value ([System.Windows.Automation.ControlType]::CheckBox)
            if ($null -eq $box) {
                $radio = Find-Named $value ([System.Windows.Automation.ControlType]::RadioButton)
                if ($null -ne $radio) {
                    $radio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                    Write-Output "selected radio $value"
                    break
                }
            }
            if ($null -eq $box) { Write-Output "No check box named '$value'."; $failed = $true; break }
            $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
            Write-Output "toggled $value"
        }
        "click" {
            $name, $mod = $value -split "\+", 2
            $el = Find-Named $name $null
            if ($null -eq $el) { Write-Output "Nothing named '$name'."; $failed = $true; break }
            $r = $el.Current.BoundingRectangle
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; click skipped."; $failed = $true; break }
            [TpgcWin]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) | Out-Null
            Start-Sleep -Milliseconds 150
            $vk = 0
            if ($mod -eq "ctrl") { $vk = 0x11 } elseif ($mod -eq "shift") { $vk = 0x10 }
            if ($vk -ne 0) { [TpgcWin]::keybd_event($vk, 0, 0, [UIntPtr]::Zero) }
            [TpgcWin]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
            [TpgcWin]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
            if ($vk -ne 0) { [TpgcWin]::keybd_event($vk, 0, 2, [UIntPtr]::Zero) }
            Start-Sleep -Milliseconds 200
            Write-Output "clicked $value"
        }
        "mouse" {
            $fx, $fy = $value -split ",", 2
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            Enter-Foreground | Out-Null
            $mx = [int]($rect.L + ($rect.R - $rect.L) * [double]$fx)
            $my = [int]($rect.T + ($rect.B - $rect.T) * [double]$fy)
            [TpgcWin]::SetCursorPos($mx - 3, $my) | Out-Null
            Start-Sleep -Milliseconds 100
            [TpgcWin]::SetCursorPos($mx, $my) | Out-Null
            Start-Sleep -Milliseconds 300
            Write-Output "mouse $value"
        }
        "tap" {
            # tap:<fx>,<fy>  left-click at that fraction of the window (0..1)
            $fx, $fy = $value -split ",", 2
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; tap skipped."; $failed = $true; break }
            [TpgcWin]::SetCursorPos([int]($rect.L + ($rect.R - $rect.L) * [double]$fx), [int]($rect.T + ($rect.B - $rect.T) * [double]$fy)) | Out-Null
            Start-Sleep -Milliseconds 150
            [TpgcWin]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
            [TpgcWin]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 400
            Write-Output "tapped $value"
        }
        "drag" {
            # drag:<fx1>,<fy1>,<fx2>,<fy2>  left-drag between two fractions of the window
            $p = $value -split "," | ForEach-Object { [double]$_ }
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; drag skipped."; $failed = $true; break }
            $w = $rect.R - $rect.L; $h = $rect.B - $rect.T
            [TpgcWin]::SetCursorPos([int]($rect.L + $w * $p[0]), [int]($rect.T + $h * $p[1])) | Out-Null
            Start-Sleep -Milliseconds 150
            [TpgcWin]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
            for ($i = 1; $i -le 10; $i++) {
                [TpgcWin]::SetCursorPos([int]($rect.L + $w * ($p[0] + ($p[2] - $p[0]) * $i / 10)), [int]($rect.T + $h * ($p[1] + ($p[3] - $p[1]) * $i / 10))) | Out-Null
                Start-Sleep -Milliseconds 30
            }
            [TpgcWin]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 400
            Write-Output "dragged $value"
        }
        "dbl" {
            # dbl:<fx>,<fy>  double-click at that fraction of the window
            $fx, $fy = $value -split ",", 2
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; dbl skipped."; $failed = $true; break }
            [TpgcWin]::SetCursorPos([int]($rect.L + ($rect.R - $rect.L) * [double]$fx), [int]($rect.T + ($rect.B - $rect.T) * [double]$fy)) | Out-Null
            Start-Sleep -Milliseconds 150
            1..2 | ForEach-Object { [TpgcWin]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); [TpgcWin]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60 }
            Start-Sleep -Milliseconds 400
            Write-Output "double-clicked $value"
        }
        "wheel" {
            # wheel:<fx>,<fy>,<notches>  scroll the wheel there (positive is up)
            $fx, $fy, $n = $value -split ",", 3
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; wheel skipped."; $failed = $true; break }
            [TpgcWin]::SetCursorPos([int]($rect.L + ($rect.R - $rect.L) * [double]$fx), [int]($rect.T + ($rect.B - $rect.T) * [double]$fy)) | Out-Null
            Start-Sleep -Milliseconds 150
            $notches = [int]$n
            # WHEEL_DELTA 120 per notch; -120 as an unsigned value for down.
            $delta = if ($notches -gt 0) { [uint32]120 } else { [uint32]4294967176 }
            for ($i = 0; $i -lt [Math]::Abs($notches); $i++) {
                [TpgcWin]::mouse_event(0x0800, 0, 0, $delta, [UIntPtr]::Zero)
                Start-Sleep -Milliseconds 60
            }
            Start-Sleep -Milliseconds 300
            Write-Output "wheel $value"
        }
        "wait" { Start-Sleep -Milliseconds ([int]$value) }
        "until" {
            # until:<button>:<ms>  waits until the button is enabled, up to the time given.
            $name, $limit = $value -split ":", 2
            $deadline = (Get-Date).AddMilliseconds([int]$limit)
            $ready = $false
            while ((Get-Date) -lt $deadline) {
                $button = Find-Named $name ([System.Windows.Automation.ControlType]::Button)
                if ($null -ne $button -and $button.Current.IsEnabled) { $ready = $true; break }
                Start-Sleep -Milliseconds 500
            }
            if (-not $ready) { Write-Output "Button '$name' was not enabled in time."; $failed = $true; break }
            Write-Output "ready $name"
        }
        "scroll" {
            # scroll:<percent>  scrolls the page to that vertical position.
            $viewers = $root.FindAll($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)))
            $done = $false
            foreach ($v in $viewers) {
                $scroll = $v.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
                if ($scroll.Current.VerticallyScrollable) { $scroll.SetScrollPercent(-1, [double]$value); $done = $true; break }
            }
            if (-not $done) { Write-Output "Nothing to scroll."; $failed = $true; break }
            Start-Sleep -Milliseconds 400
            Write-Output "scrolled $value"
        }
        "type" {
            # type:<edit name>=<text>  sets the text of an edit box, such as "File name:" in a save dialog.
            $name, $text = $value -split "=", 2
            $edit = Find-Named $name ([System.Windows.Automation.ControlType]::Edit)
            if ($null -eq $edit) {
                $box = Find-Named $name ([System.Windows.Automation.ControlType]::ComboBox)
                if ($null -ne $box) { $edit = $box.FindFirst($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))) }
            }
            if ($null -eq $edit) { Write-Output "No edit box named '$name'."; $failed = $true; break }
            $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text)
            Write-Output "typed $name"
        }
        "keys" {
            # keys:<text>  sends key strokes to the current window (SendKeys syntax), for native dialogs
            # whose edit boxes UI Automation cannot reach, for example keys:%n then keys:C:\out.html{ENTER}.
            if (-not (Enter-Foreground)) { Write-Output "The window could not be brought to the front; keys skipped."; $failed = $true; break }
            [System.Windows.Forms.SendKeys]::SendWait($value)
            Start-Sleep -Milliseconds 200
            Write-Output "keys sent"
        }
        "text" {
            # Prints every visible text, to read status lines.
            $texts = $root.FindAll($tree, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
            foreach ($t in $texts) { if ($t.Current.Name) { Write-Output ("text: " + $t.Current.Name) } }
        }
        "shot" {
            # PrintWindow draws the window itself, so another window in front does not spoil the picture.
            $rect = New-Object TpgcWin+RECT
            [TpgcWin]::GetWindowRect($handle, [ref]$rect) | Out-Null
            $bitmap = New-Object System.Drawing.Bitmap ($rect.R - $rect.L), ($rect.B - $rect.T)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            $dc = $graphics.GetHdc()
            [TpgcWin]::PrintWindow($handle, $dc, 2) | Out-Null
            $graphics.ReleaseHdc($dc)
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
