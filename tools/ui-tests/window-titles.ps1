# Lists the app's top-level windows with class and title, so the single
# instance lookup can be matched against what is really there.

$src = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class Wins
{
    private delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr d);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

    public static List<string> For(uint targetPid)
    {
        var found = new List<string>();
        EnumWindows((h, d) =>
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid != targetPid) return true;

            var title = new StringBuilder(512);
            GetWindowTextW(h, title, 512);
            var cls = new StringBuilder(512);
            GetClassNameW(h, cls, 512);

            found.Add(string.Format("hwnd={0} visible={1} class='{2}' title='{3}'",
                h, IsWindowVisible(h), cls, title));
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
"@
Add-Type -TypeDefinition $src

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

$p = Start-Process -FilePath "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe" -PassThru
Start-Sleep -Seconds 8

foreach ($w in [Wins]::For([uint32]$p.Id)) { Write-Host "  $w" }

Stop-Process -Id $p.Id -Force
