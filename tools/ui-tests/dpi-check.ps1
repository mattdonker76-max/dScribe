# Reports the app's DPI awareness and the DPI of each monitor.
#
# A process that is not per-monitor aware gets its window bitmap-stretched by
# Windows on any display whose scaling differs, and input coordinates are
# translated behind its back -- which is where wheel input goes missing.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Release\net9.0-windows10.0.19041.0\win-x64\RadioTranscriber.App.exe"
)

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class DpiProbe
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    // This script has to declare awareness before it asks anything about
    // displays. An unaware process is told every monitor is 96 DPI at 100%
    // scaling, and is handed virtualised sizes -- so the report would claim a
    // 2560x1600 panel at 150% is a 1707x1067 panel at 100%, and a mixed-DPI
    // setup would look uniform. That is the report being wrong about precisely
    // the thing it exists to measure.
    public static bool DeclareAware() { return SetProcessDpiAwarenessContext((IntPtr)(-4)); }

    [DllImport("shcore.dll")]
    public static extern int GetProcessDpiAwareness(IntPtr hprocess, out int awareness);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint x, out uint y);

    private delegate bool MonitorEnumProc(IntPtr hmon, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hmon, ref MONITORINFOEX info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public int mLeft, mTop, mRight, mBottom;
        public int wLeft, wTop, wRight, wBottom;
        public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string device;
    }

    public static List<string> Monitors()
    {
        var results = new List<string>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, hdc, rect, data) =>
        {
            var info = new MONITORINFOEX();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            GetMonitorInfoW(hmon, ref info);

            uint dx, dy;
            GetDpiForMonitor(hmon, 0, out dx, out dy);   // MDT_EFFECTIVE_DPI

            results.Add(string.Format("{0}  {1}x{2} at {3},{4}  DPI {5} = {6}% scaling{7}",
                info.device, info.mRight - info.mLeft, info.mBottom - info.mTop,
                info.mLeft, info.mTop, dx, (int)(dx / 96.0 * 100),
                (info.flags & 1) != 0 ? "  (primary)" : ""));
            return true;
        }, IntPtr.Zero);
        return results;
    }
}
"@

[DpiProbe]::DeclareAware() | Out-Null

Write-Host "=== Monitors ==="
foreach ($m in [DpiProbe]::Monitors()) { Write-Host "  $m" }

# The app is only correct on a display whose scaling is not 100%. A DPI-unaware
# build behaves identically to a correct one at 100%, because there is nothing
# to translate -- so a pass there is not evidence of anything. Say so, rather
# than letting a future run draw comfort from the wrong display.
$scaled = @([DpiProbe]::Monitors() | Where-Object { $_ -notmatch "= 100% scaling" })
if ($scaled.Count -eq 0) {
    Write-Host ""
    Write-Host "  NOTE: every display is at 100% scaling. Wheel tests cannot detect a"
    Write-Host "        DPI-awareness regression on this setup -- use a scaled display."
}

Write-Host ""
Write-Host "=== Process DPI awareness ==="
$names = @{ 0 = "UNAWARE - Windows stretches the window and rewrites its coordinates";
            1 = "System aware - correct on one scaling factor only";
            2 = "Per-monitor aware - correct on every display" }

$proc = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 7

$awareness = 0
$hr = [DpiProbe]::GetProcessDpiAwareness($proc.Handle, [ref]$awareness)
if ($hr -ne 0) { Write-Host ("  query failed, hr=0x{0:X}" -f $hr) }
else { Write-Host ("  RadioTranscriber.App : {0}  {1}" -f $awareness, $names[$awareness]) }

$explorer = Get-Process -Name explorer -ErrorAction SilentlyContinue | Select-Object -First 1
if ($explorer) {
    $a2 = 0
    if ([DpiProbe]::GetProcessDpiAwareness($explorer.Handle, [ref]$a2) -eq 0) {
        Write-Host ("  explorer.exe (control): {0}  {1}" -f $a2, $names[$a2])
    }
}

Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
