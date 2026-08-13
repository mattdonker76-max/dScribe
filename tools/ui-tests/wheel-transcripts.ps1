# Wheel test aimed at a real transcript card.
#
# The page-level test aims at the centre of the ScrollViewer's reported
# rectangle, which is not proof the pointer is over anything. This finds actual
# text on the page and turns the wheel over that.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Release\net9.0-windows10.0.19041.0\win-x64\RadioTranscriber.App.exe"
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$native = @"
[DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, int data, IntPtr extra);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
public struct PT { public int X; public int Y; }
"@
Add-Type -MemberDefinition $native -Name Win2 -Namespace T -ErrorAction SilentlyContinue

$AE = [System.Windows.Automation.AutomationElement]
$SP = [System.Windows.Automation.ScrollPattern]
$TS = [System.Windows.Automation.TreeScope]

$proc = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 7

$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
$win = $null
for ($i = 0; $i -lt 20 -and -not $win; $i++) {
    $win = $AE::RootElement.FindFirst($TS::Children, $cond)
    if (-not $win) { Start-Sleep -Milliseconds 500 }
}
if (-not $win) { Write-Host "FAIL: no window"; exit 1 }

$hwnd = [IntPtr]$win.Current.NativeWindowHandle
[T.Win2]::SetWindowPos($hwnd, [IntPtr](-1), 0, 0, 0, 0, 0x0041) | Out-Null
[T.Win2]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 1200

$w = $win.Current.BoundingRectangle
Write-Host ("window {0},{1} {2}x{3}" -f [int]$w.X, [int]$w.Y, [int]$w.Width, [int]$w.Height)

# Go to Transcripts.
$nameCond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, "Transcripts")
$item = $win.FindFirst($TS::Descendants, $nameCond)
$item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
Start-Sleep -Seconds 4

# The page ScrollViewer.
$scrollCond = New-Object System.Windows.Automation.PropertyCondition($AE::IsScrollPatternAvailableProperty, $true)
$sv = $null
foreach ($e in $win.FindAll($TS::Descendants, $scrollCond)) {
    $p = $e.GetCurrentPattern($SP::Pattern)
    $r = $e.Current.BoundingRectangle
    if ($p.Current.VerticallyScrollable -and $r.Width -gt 800) { $sv = $e }
}
if (-not $sv) { Write-Host "no page scrollviewer"; $proc.Kill(); exit 2 }
$pat = $sv.GetCurrentPattern($SP::Pattern)

# Find text elements that sit inside the window and inside the ScrollViewer --
# these are real transcript cards, so the pointer is provably over content.
$textCond = New-Object System.Windows.Automation.PropertyCondition(
    $AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
$svRect = $sv.Current.BoundingRectangle

$targets = @()
foreach ($t in $win.FindAll($TS::Descendants, $textCond)) {
    $r = $t.Current.BoundingRectangle
    if ($r.Width -le 0 -or $r.Height -le 0) { continue }
    if ($r.Top -lt $svRect.Top + 20 -or $r.Bottom -gt $svRect.Bottom - 20) { continue }
    if ($r.Bottom -gt $w.Bottom - 80) { continue }
    $targets += $t
}

Write-Host ("text elements usable as aim points: {0}" -f $targets.Count)
if ($targets.Count -eq 0) { $proc.Kill(); exit 3 }

$old = New-Object T.Win2+PT
[T.Win2]::GetCursorPos([ref]$old) | Out-Null

foreach ($t in ($targets | Select-Object -First 4)) {
    $r = $t.Current.BoundingRectangle
    $x = [int]($r.X + $r.Width / 2)
    $y = [int]($r.Y + $r.Height / 2)

    $pat.SetScrollPercent(-1, 0)
    Start-Sleep -Milliseconds 500
    $before = $pat.Current.VerticalScrollPercent

    [T.Win2]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 400
    for ($i = 0; $i -lt 6; $i++) {
        [T.Win2]::mouse_event(0x0800, 0, 0, -120, [IntPtr]::Zero)
        Start-Sleep -Milliseconds 200
    }
    Start-Sleep -Milliseconds 900
    $after = $pat.Current.VerticalScrollPercent

    $name = $t.Current.Name
    if ($name.Length -gt 40) { $name = $name.Substring(0, 40) }
    Write-Host ("over '{0}' at {1},{2}: before={3:F2} after={4:F2} {5}" -f `
        $name, $x, $y, $before, $after,
        $(if ($after -gt $before) { "WORKS" } else { "DEAD" }))
}

[T.Win2]::SetCursorPos($old.X, $old.Y) | Out-Null
try { Stop-Process -Id $proc.Id -Force -ErrorAction Stop } catch {}
