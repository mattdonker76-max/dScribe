# Checks that the window reopens where it was, and -- the part that matters --
# that it still opens somewhere visible when where it was no longer exists.
#
# Restoring a saved position blindly is the classic way to make an app open
# completely invisible: a window remembered on an external monitor is nowhere at
# all once that monitor is unplugged. That case is simulated here by writing a
# saved position at coordinates no connected display occupies, which is exactly
# what an unplugged monitor leaves behind.
#
# BACKS UP AND RESTORES settings.json. It edits the real settings file, because
# that is the file the app reads.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

$settingsPath = Join-Path $env:LOCALAPPDATA "RadioTranscriber\settings.json"

# Per-monitor aware before touching any display or window geometry, or every
# coordinate below is in a virtualised space that does not match the app's.
Add-Type -MemberDefinition @"
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(IntPtr c, string n);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RC r);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
public struct RC { public int Left; public int Top; public int Right; public int Bottom; }
"@ -Name W -Namespace P -ErrorAction SilentlyContinue
[P.W]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null

# Finding the window by title alone is not safe enough here. Any leftover
# instance, or one the single-instance guard handed over to, answers to the
# same title -- and a stale window sitting in a perfectly normal position will
# happily report PASS for a build that actually opens its window off-screen.
# That false pass happened, on the one case that matters most. Ask instead for
# the window belonging to the process this test just started.
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class ByPid {
    private delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr d);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

    public static IntPtr Find(uint wanted, string title) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, d) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid != wanted) return true;
            var sb = new StringBuilder(256);
            GetWindowTextW(h, sb, sb.Capacity);
            if (sb.ToString() != title) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
"@ -ErrorAction SilentlyContinue

Add-Type -TypeDefinition @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Mon {
    private delegate bool Proc(IntPtr h, IntPtr d, IntPtr r, IntPtr x);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr a, IntPtr b, Proc p, IntPtr d);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr h, ref MI i);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr h, int t, out uint x, out uint y);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct MI { public int cb; public int mL,mT,mR,mB; public int wL,wT,wR,wB; public uint f;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string d; }
    // left, top, right, bottom, isPrimary, dpi
    public static List<int[]> Work() {
        var l = new List<int[]>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h,d,r,x) => {
            var i = new MI(); i.cb = Marshal.SizeOf(typeof(MI)); GetMonitorInfoW(h, ref i);
            uint dx, dy; GetDpiForMonitor(h, 0, out dx, out dy);
            l.Add(new int[]{ i.wL, i.wT, i.wR, i.wB, (i.f & 1) != 0 ? 1 : 0, (int)dx }); return true;
        }, IntPtr.Zero);
        return l;
    }
}
"@ -ErrorAction SilentlyContinue

function Stop-App { Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Seconds 2 }

# Returns $null if there is no window -- and says why, loudly. A crash in the
# restore path shows up here as "no window", and the first version of this
# script reported that as blank fields inside an otherwise normal-looking line,
# which read as a puzzling result rather than as the app being dead.
function Get-Bounds {
    param([int]$Pid_ = 0)

    $alive = (Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Measure-Object).Count

    $h = if ($Pid_ -gt 0) { [ByPid]::Find([uint32]$Pid_, "Radio Transcriber") }
         else { [P.W]::FindWindow([IntPtr]::Zero, "Radio Transcriber") }

    if ($h -eq 0) {
        if ($alive -eq 0) {
            Write-Host "  *** the app is not running -- it crashed or exited during startup ***"
            $log = Join-Path $env:LOCALAPPDATA "RadioTranscriber\crash.log"
            if (Test-Path $log) {
                $last = (Get-Content $log | Select-String "^\s+at RadioTranscriber" | Select-Object -First 1)
                if ($last) { Write-Host ("  crash.log top frame:{0}" -f $last.Line) }
            }
        } else {
            Write-Host "  *** process alive but no window titled 'Radio Transcriber' ***"
        }
        return $null
    }

    $r = New-Object P.W+RC
    [P.W]::GetWindowRect($h, [ref]$r) | Out-Null
    return @{ Hwnd = $h; L = $r.Left; T = $r.Top; W = $r.Right - $r.Left; H = $r.Bottom - $r.Top;
              Visible = [P.W]::IsWindowVisible($h) }
}

# Is the window meaningfully on a connected display? This is the question the
# whole feature exists to keep answerable as "yes".
function Test-OnScreen($b) {
    foreach ($m in [Mon]::Work()) {
        $ow = [Math]::Min($b.L + $b.W, $m[2]) - [Math]::Max($b.L, $m[0])
        $oh = [Math]::Min($b.T + $b.H, $m[3]) - [Math]::Max($b.T, $m[1])
        if ($ow -ge 200 -and $oh -ge 120) { return $true }
    }
    return $false
}

function Set-SavedBounds($x, $y, $w, $h, $dpi) {
    $j = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $bounds = [PSCustomObject]@{ x = $x; y = $y; width = $w; height = $h; maximized = $false; dpi = $dpi }
    if ($j.PSObject.Properties.Name -contains "windowBounds") { $j.windowBounds = $bounds }
    else { $j | Add-Member -NotePropertyName windowBounds -NotePropertyValue $bounds }
    $j | ConvertTo-Json -Depth 10 | Set-Content $settingsPath -Encoding utf8
}

Write-Host "=== Displays ==="
$mons = [Mon]::Work()
for ($i = 0; $i -lt $mons.Count; $i++) {
    Write-Host ("  [{0}] work area {1},{2} to {3},{4}{5}" -f ($i+1), $mons[$i][0], $mons[$i][1],
        $mons[$i][2], $mons[$i][3], $(if ($mons[$i][4]) { "  (primary)" } else { "" }))
}

$backup = "$settingsPath.placement-test-backup"
Copy-Item $settingsPath $backup -Force
Write-Host "settings.json backed up to $backup"

try {
    Stop-App

    Write-Host ""
    Write-Host "=== Case 1: reopens on the display it was closed on ==="
    # Park it on the last display in the list, which is not the primary.
    $target = $mons[$mons.Count - 1]
    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 8
    $b = Get-Bounds $proc.Id
    if (-not $b) { Write-Host "  FAIL: no window on first launch"; exit 1 }

    [P.W]::SetWindowPos($b.Hwnd, [IntPtr]::Zero, $target[0] + 60, $target[1] + 60, 0, 0, 0x0001) | Out-Null
    Start-Sleep -Seconds 2
    $moved = Get-Bounds $proc.Id
    Write-Host ("  moved to {0},{1}" -f $moved.L, $moved.T)

    Stop-App     # a force kill skips the save, so close politely instead
    Start-Sleep -Seconds 1

    # Stop-Process does not run the Closing handler, so write what the app
    # would have written and check the restore half. The save half is covered
    # by Case 4.
    Set-SavedBounds $moved.L $moved.T $moved.W $moved.H 96

    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 8
    $b = Get-Bounds $proc.Id
    if (-not $b) {
        Write-Host "  FAIL - no window after the relaunch"
    } else {
        $onTarget = $b.L -ge $target[0] -and $b.L -lt $target[2]
        Write-Host ("  reopened at {0},{1}  on the same display: {2}" -f $b.L, $b.T, $onTarget)
        Write-Host ("  {0}" -f $(if ($onTarget) { "PASS" } else { "FAIL" }))
    }

    Write-Host ""
    Write-Host "=== Case 2: saved display is gone (the unplugged monitor) ==="
    Stop-App
    # Coordinates far outside every connected display -- what an unplugged
    # monitor's position looks like on the next launch.
    #
    # The parentheses are load-bearing. Written as `Set-SavedBounds -12000
    # -9000 ...` PowerShell reads the leading minus signs as parameter names,
    # so x and y are never bound and the file keeps whatever it had. The app
    # then had nothing off-screen to restore, default-placed its window, and
    # this case reported PASS against a build that genuinely opens invisible --
    # a false pass on the one case that matters most. The giveaway was the
    # reported position creeping between runs (76,76 then 152,152 then
    # 342,342): that is Windows cascading a default-placed window, not a
    # fallback doing its job.
    Set-SavedBounds (-12000) (-9000) 1500 950 96
    Write-Host "  saved position set to -12000,-9000 (no display there)"

    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 8
    $b = Get-Bounds $proc.Id
    if (-not $b) {
        Write-Host "  FAIL: no window at all"
    } else {
        $ok = $b.Visible -and (Test-OnScreen $b)
        Write-Host ("  opened at {0},{1} {2}x{3}  visible={4}  on a real display={5}" -f `
            $b.L, $b.T, $b.W, $b.H, $b.Visible, (Test-OnScreen $b))
        Write-Host ("  {0}" -f $(if ($ok) { "PASS" } else { "FAIL - the app opened invisible" }))
    }

    Write-Host ""
    Write-Host "=== Case 3: saved size came from a different scaling ==="
    Stop-App
    # Restore a window saved at 144 DPI onto a display running at a different
    # DPI. It must come back resized by the ratio, not at its stored pixel size
    # -- 2250x1425 is comfortable at 150% and oversized at 100%.
    #
    # Picking a display whose DPI actually differs is the whole point. An
    # earlier version put it on the primary, which is also 144 DPI here, so the
    # scale factor was 1 and the case passed without testing anything.
    $savedDpi = 144
    $other = $mons | Where-Object { $_[5] -ne $savedDpi } | Select-Object -First 1

    if (-not $other) {
        Write-Host ("  SKIPPED - every display is at {0} DPI, so there is no rescale to test." -f $savedDpi)
        Write-Host "  This is not a pass."
    } else {
        $expected = [int](2250 * $other[5] / $savedDpi)
        Set-SavedBounds ($other[0] + 40) ($other[1] + 40) 2250 1425 $savedDpi
        $proc = Start-Process -FilePath $Exe -PassThru
        Start-Sleep -Seconds 8
        $b = Get-Bounds $proc.Id
        if (-not $b) {
            Write-Host "  FAIL - no window"
        } else {
            $close = [Math]::Abs($b.W - $expected) -le 40
            Write-Host ("  saved 2250 wide at {0} DPI, restored onto a {1} DPI display" -f $savedDpi, $other[5])
            Write-Host ("  expected about {0} wide, got {1}x{2}" -f $expected, $b.W, $b.H)
            Write-Host ("  fits its display: {0}" -f (Test-OnScreen $b))
            Write-Host ("  {0}" -f $(if ($close -and (Test-OnScreen $b) -and $b.Visible) { "PASS" } else { "FAIL" }))
        }
    }

    Write-Host ""
    Write-Host "=== Case 4: closing the window actually records the position ==="
    Stop-App
    Set-SavedBounds 0 0 1500 950 96
    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 8
    $b = Get-Bounds $proc.Id
    $target = $mons[$mons.Count - 1]
    if (-not $b) {
        Write-Host "  FAIL - no window to move"
        return
    }
    [P.W]::SetWindowPos($b.Hwnd, [IntPtr]::Zero, $target[0] + 120, $target[1] + 120, 0, 0, 0x0001) | Out-Null
    Start-Sleep -Seconds 2

    # WM_CLOSE, which runs the Closing handler -- unlike Stop-Process.
    $null = (Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue |
             ForEach-Object { $_.CloseMainWindow() })
    Start-Sleep -Seconds 4

    $saved = (Get-Content $settingsPath -Raw | ConvertFrom-Json).windowBounds
    $recorded = $saved.x -eq ($target[0] + 120)
    Write-Host ("  window moved to {0},{1}; settings.json now holds {2},{3}" -f `
        ($target[0] + 120), ($target[1] + 120), $saved.x, $saved.y)
    Write-Host ("  {0}" -f $(if ($recorded) { "PASS" } else { "FAIL - close did not save the position" }))
}
finally {
    Stop-App
    Copy-Item $backup $settingsPath -Force
    Remove-Item $backup -Force -ErrorAction SilentlyContinue
    Write-Host ""
    Write-Host "settings.json restored."
}

