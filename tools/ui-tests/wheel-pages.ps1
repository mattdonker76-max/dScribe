# Wheel-scroll test across every page.
#
# Leaves the window at whatever size the app chose -- resizing the HWND from
# outside leaves the XAML island laid out at the old size, and wheel input then
# does nothing, which is a fault in the harness rather than the app.
#
# Selects nav items (safe) and turns the wheel. It clicks nothing else, which
# matters on Settings, where the buttons delete things.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe",

    # Which display to test on. The numbering is EnumDisplayMonitors order,
    # which is not the numbering Windows Settings shows -- the script prints
    # every display with its position and scaling before it starts, so read
    # that list and pick from it rather than guessing.
    #
    # A pass on one display says nothing about the others. That is not caution:
    # four consecutive runs concluded "works fine" while testing the display
    # the bug was not on. Scaling matters most of all, because a display at a
    # different percentage than the one before it exercises WM_DPICHANGED.
    [int]$Monitor = 1
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

# This display runs at 150%. PowerShell is not per-monitor DPI aware by
# default, so UI Automation hands back rectangles in a virtualised coordinate
# space while SetCursorPos works in real pixels -- a 1.5x error that puts the
# pointer outside the window and makes a working app look broken. Declare
# awareness before touching UIA.
$dpi = @"
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
"@
Add-Type -MemberDefinition $dpi -Name Dpi -Namespace T -ErrorAction SilentlyContinue
[T.Dpi]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null   # PER_MONITOR_AWARE_V2

$native = @"
[DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, int data, IntPtr extra);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RC r);
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
public struct RC { public int Left; public int Top; public int Right; public int Bottom; }
public struct PT { public int X; public int Y; }
"@
Add-Type -MemberDefinition $native -Name Win -Namespace T -ErrorAction SilentlyContinue

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class Displays
{
    private delegate bool Proc(IntPtr hmon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, Proc p, IntPtr d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hmon, ref MI info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint x, out uint y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MI
    {
        public int cbSize;
        public int mL, mT, mR, mB;
        public int wL, wT, wR, wB;
        public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string device;
    }

    // left, top, width, height, dpi, isPrimary
    public static List<int[]> All()
    {
        var list = new List<int[]>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, hdc, rect, data) =>
        {
            var info = new MI();
            info.cbSize = Marshal.SizeOf(typeof(MI));
            GetMonitorInfoW(hmon, ref info);
            uint dx, dy;
            GetDpiForMonitor(hmon, 0, out dx, out dy);
            list.Add(new int[] { info.wL, info.wT, info.wR - info.wL, info.wB - info.wT,
                                 (int)dx, (info.flags & 1) != 0 ? 1 : 0 });
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@ -ErrorAction SilentlyContinue

$WHEEL = 0x0800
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

$mons = [Displays]::All()
Write-Host "=== Displays ==="
for ($i = 0; $i -lt $mons.Count; $i++) {
    $m = $mons[$i]
    Write-Host ("  [{0}] work area {1},{2} {3}x{4}  DPI {5} = {6}%{7}" -f `
        ($i + 1), $m[0], $m[1], $m[2], $m[3], $m[4], [int]($m[4] / 96 * 100),
        $(if ($m[5]) { "  (primary)" } else { "" }))
}
if ($Monitor -gt $mons.Count) { Write-Host "no such display"; Stop-Process -Id $proc.Id -Force; exit 1 }

$m = $mons[$Monitor - 1]
Write-Host ("Testing on display {0}" -f $Monitor)

# Move the window to the target display -- move only, never resize.
#
# SWP_NOSIZE is not optional. Resizing the HWND from outside leaves the XAML
# island laid out at the old size, and in that state the wheel genuinely does
# nothing anywhere: a real WinUI behaviour, but not one a user can reach, so it
# is a harness fault reported as an app bug. This previously passed a width and
# height and got away with it only because every move crossed a scaling
# boundary, and the WM_DPICHANGED relayout hid the damage. With two displays at
# the same scale there is no such rescue.
#
# If the window is too big for the target display the app is free to rescale it
# itself on WM_DPICHANGED -- doing that correctly is part of what is under test.
$SWP_NOSIZE = 0x0001
$SWP_SHOWWINDOW = 0x0040
[T.Win]::SetWindowPos($hwnd, [IntPtr](-1), $m[0] + 20, $m[1] + 20, 0, 0,
                      $SWP_NOSIZE -bor $SWP_SHOWWINDOW) | Out-Null
[T.Win]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Seconds 3

$old = New-Object T.Win+PT
[T.Win]::GetCursorPos([ref]$old) | Out-Null

# Both coordinate spaces are physical pixels, because this process declared
# PER_MONITOR_AWARE_V2 above, so no conversion is needed and the factor is 1.
#
# It used to be derived as (UIA desktop width / SM_CXSCREEN). That is unsound
# with more than one display: SM_CXSCREEN is the *primary* display's width,
# while UIA's root rectangle can span the whole virtual desktop. Across three
# monitors that ratio is about 3, and dividing every target coordinate by three
# puts the pointer nowhere near the window -- every page would report DEAD.
$scale = 1.0

# Verify rather than assume, since a silent mismatch is exactly what produced
# the earlier false failures. GetWindowRect is unambiguously physical pixels,
# so UIA's rectangle for the same window must agree with it.
$wr = New-Object T.Win+RC
[T.Win]::GetWindowRect($hwnd, [ref]$wr) | Out-Null
$uiaW = $win.Current.BoundingRectangle.Width
$rawW = $wr.Right - $wr.Left
Write-Host ("coordinate spaces: GetWindowRect {0}px, UIA {1}px" -f $rawW, [int]$uiaW)
if ([Math]::Abs($uiaW - $rawW) -gt 4) {
    Write-Host ("  WARNING: the two disagree by {0}px. Results below are not trustworthy." -f `
        [int][Math]::Abs($uiaW - $rawW))
}

function Test-Wheel($label) {
    $scrollCond = New-Object System.Windows.Automation.PropertyCondition($AE::IsScrollPatternAvailableProperty, $true)
    $found = $win.FindAll($TS::Descendants, $scrollCond)

    $best = $null; $bestArea = 0
    foreach ($e in $found) {
        $p = $e.GetCurrentPattern($SP::Pattern)
        $r = $e.Current.BoundingRectangle

        # UIA reports an offscreen or collapsed element as an infinite
        # rectangle. Printing one throws, and worse, its area beats every real
        # candidate -- so if such an element were ever scrollable it would be
        # picked as the target and the wheel would be aimed at nothing.
        # Only formatting order kept that from happening.
        if ([double]::IsInfinity($r.Width) -or [double]::IsInfinity($r.Height) -or
            [double]::IsNaN($r.Width) -or [double]::IsNaN($r.Height)) {
            Write-Host ("               candidate {0,-22} offscreen (infinite bounds) - skipped" -f `
                $e.Current.ControlType.ProgrammaticName.Replace("ControlType.", ""))
            continue
        }
        Write-Host ("               candidate {0,-22} rect {1},{2} {3}x{4} vScrollable={5} viewSize={6:F1}" -f `
            $e.Current.ControlType.ProgrammaticName.Replace("ControlType.", ""),
            [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height,
            $p.Current.VerticallyScrollable, $p.Current.VerticalViewSize)
        if (-not $p.Current.VerticallyScrollable) { continue }
        $area = $r.Width * $r.Height
        if ($area -gt $bestArea) { $best = $e; $bestArea = $area }
    }

    if (-not $best) { Write-Host ("{0,-14} no scrollable content (nothing to test)" -f $label); return }

    $p = $best.GetCurrentPattern($SP::Pattern)
    $r = $best.Current.BoundingRectangle

    # UIA reports an element's unclipped bounds, so a ScrollViewer taller than
    # the window sticks out below it. Aiming at the centre of that rect lands
    # on the desktop or the status bar and proves nothing. Clip to what is
    # actually visible, and keep clear of the status bar along the bottom.
    #
    # $scale is 1 -- see the note where it is set. The divisions are kept so
    # the conversion has one obvious place to live if a future setup ever needs
    # it again.
    $r = New-Object System.Windows.Rect ($r.X / $scale), ($r.Y / $scale), ($r.Width / $scale), ($r.Height / $scale)

    $w = $win.Current.BoundingRectangle
    $left   = [Math]::Max($r.Left,   $w.Left / $scale)
    $right  = [Math]::Min($r.Right,  $w.Right / $scale)
    $top    = [Math]::Max($r.Top,    $w.Top / $scale)
    $bottom = [Math]::Min($r.Bottom, $w.Bottom / $scale - 46)
    Write-Host ("{0,-14} visible area {1},{2} to {3},{4}" -f $label, [int]$left, [int]$top, [int]$right, [int]$bottom)
    $r = New-Object System.Windows.Rect $left, $top, ($right - $left), ($bottom - $top)

    # Try several points across the width. If the wheel works over the content
    # but not over empty space beside it, the gap is hit-testing, not scrolling.
    foreach ($frac in 0.25, 0.5, 0.8) {
        $p.SetScrollPercent(-1, 0)
        Start-Sleep -Milliseconds 500
        $before = $p.Current.VerticalScrollPercent

        $x = [int]($r.X + $r.Width * $frac)
        $y = [int]($r.Y + $r.Height / 2)
        [T.Win]::SetCursorPos($x, $y) | Out-Null
        Start-Sleep -Milliseconds 400
        for ($i = 0; $i -lt 6; $i++) {
            [T.Win]::mouse_event($WHEEL, 0, 0, -120, [IntPtr]::Zero)
            Start-Sleep -Milliseconds 200
        }
        Start-Sleep -Milliseconds 900
        $after = $p.Current.VerticalScrollPercent

        Write-Host ("               x={0,-5} ({1,4:P0} across)  before={2,-6:F1} after={3,-6:F1} {4}" -f `
            $x, $frac, $before, $after,
            $(if ($after -gt $before) { "WORKS" } else { "DEAD" }))
    }
}

Test-Wheel "Dashboard"

foreach ($page in @("Transcripts", "Alerts", "Statistics", "Talkgroups", "Unit Logbook", "Settings")) {
    $nameCond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $page)
    $item = $win.FindFirst($TS::Descendants, $nameCond)
    if (-not $item) { Write-Host ("{0,-14} nav item not found" -f $page); continue }

    try {
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } catch {
        try { $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        catch { Write-Host ("{0,-14} could not select" -f $page); continue }
    }

    Start-Sleep -Seconds 3
    Test-Wheel $page
}

# The states a user actually puts the window in. Maximising and restoring both
# resize the window, and a hide/show is what closing to the tray and reopening
# does -- any of which could leave input wired up differently than at launch.
Write-Host ""
Write-Host "=== after maximise ==="
[T.Win]::ShowWindow($hwnd, 3) | Out-Null      # SW_MAXIMIZE
Start-Sleep -Seconds 2
Test-Wheel "Maximised"

Write-Host ""
Write-Host "=== after restore down ==="
[T.Win]::ShowWindow($hwnd, 9) | Out-Null      # SW_RESTORE
Start-Sleep -Seconds 2
Test-Wheel "Restored"

Write-Host ""
Write-Host "=== after hide then show (the tray round trip) ==="
[T.Win]::ShowWindow($hwnd, 0) | Out-Null      # SW_HIDE
Start-Sleep -Seconds 2
[T.Win]::ShowWindow($hwnd, 5) | Out-Null      # SW_SHOW
[T.Win]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Seconds 2
Test-Wheel "From tray"

# Dragging the window onto a display with different scaling raises
# WM_DPICHANGED, and the app has to relayout at the new scale by itself -- that
# is the promise it makes by declaring per-monitor awareness in app.manifest.
# Until a display at a different percentage existed, this path had never run.
$other = $null
for ($i = 0; $i -lt $mons.Count; $i++) {
    if ($mons[$i][4] -ne $m[4]) { $other = $i; break }
}

if ($null -eq $other) {
    Write-Host ""
    Write-Host "=== no display at a different scaling: skipping the DPI change test ==="
    Write-Host "  Every display is at $([int]($m[4] / 96 * 100))%, so WM_DPICHANGED never fires."
    Write-Host "  This is NOT a pass -- the rescale path was not exercised at all."
} else {
    $o = $mons[$other]
    Write-Host ""
    Write-Host ("=== after moving from {0}% to {1}% scaling ===" -f `
        [int]($m[4] / 96 * 100), [int]($o[4] / 96 * 100))

    [T.Win]::SetWindowPos($hwnd, [IntPtr](-1), $o[0] + 20, $o[1] + 20, 0, 0,
                          $SWP_NOSIZE -bor $SWP_SHOWWINDOW) | Out-Null
    [T.Win]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Seconds 3

    # The app is expected to have resized itself in response. Report it either
    # way: a window that did not change size across a 150%-to-100% move has
    # probably not handled the message, even if the wheel still works.
    $after = New-Object T.Win+RC
    [T.Win]::GetWindowRect($hwnd, [ref]$after) | Out-Null
    Write-Host ("  window {0}x{1} before, {2}x{3} after" -f `
        $rawW, ($wr.Bottom - $wr.Top), ($after.Right - $after.Left), ($after.Bottom - $after.Top))

    Test-Wheel "After DPI change"

    # And back again, because the return trip is a separate relayout.
    Write-Host ""
    Write-Host ("=== after moving back to {0}% scaling ===" -f [int]($m[4] / 96 * 100))
    [T.Win]::SetWindowPos($hwnd, [IntPtr](-1), $m[0] + 20, $m[1] + 20, 0, 0,
                          $SWP_NOSIZE -bor $SWP_SHOWWINDOW) | Out-Null
    [T.Win]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Seconds 3
    Test-Wheel "Back again"
}

[T.Win]::SetCursorPos($old.X, $old.Y) | Out-Null
try { Stop-Process -Id $proc.Id -Force -ErrorAction Stop } catch {}
