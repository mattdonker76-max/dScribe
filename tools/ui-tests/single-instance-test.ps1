# Checks that a second launch hands over to the first instead of running.
#
# Two cases, because they fail differently: a second launch with the first
# window visible, and one with the first hidden in the tray -- the second is the
# realistic way a user ends up with two copies, since closing the window only
# hides it.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

# The class-name argument is declared as IntPtr, not string: PowerShell turns
# $null into an empty string when binding to a string parameter, and an empty
# class name matches nothing, so FindWindow silently returns 0.
$native = @"
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(IntPtr c, string n);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
"@
Add-Type -MemberDefinition $native -Name Si -Namespace T -ErrorAction SilentlyContinue

function Count-Apps { (Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Measure-Object).Count }

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

Write-Host "=== Case 1: second launch with the first window visible ==="
$first = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 8
Write-Host ("  after first launch : {0} process(es)" -f (Count-Apps))

$hwnd = [T.Si]::FindWindow([IntPtr]::Zero, "Radio Transcriber")
Write-Host ("  first instance window: {0}" -f $hwnd)

$second = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 8
$n = Count-Apps
$fg = [T.Si]::GetForegroundWindow()
Write-Host ("  after second launch: {0} process(es)  second exited={1}" -f $n, $second.HasExited)
Write-Host ("  first instance brought to front: {0}" -f ($fg -eq $hwnd))
Write-Host ("  {0}" -f $(if ($n -eq 1 -and $second.HasExited -and $fg -eq $hwnd) { "PASS" } else { "FAIL" }))

Write-Host ""
Write-Host "=== Case 2: second launch while the first is hidden in the tray ==="
Write-Host ("  window: {0}" -f $hwnd)
[T.Si]::ShowWindow($hwnd, 0) | Out-Null      # SW_HIDE, as closing to the tray does
Start-Sleep -Seconds 2
Write-Host ("  window visible while hidden : {0}" -f [T.Si]::IsWindowVisible($hwnd))

$third = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 8
$n = Count-Apps
$visible = [T.Si]::IsWindowVisible($hwnd)
Write-Host ("  after third launch : {0} process(es)  third exited={1}" -f $n, $third.HasExited)
Write-Host ("  first window restored to visible: {0}" -f $visible)
Write-Host ("  {0}" -f $(if ($n -eq 1 -and $third.HasExited -and $visible) { "PASS" } else { "FAIL" }))

Write-Host ""
Write-Host "=== Case 3: two launches racing at cold start ==="
Write-Host "  Cases 1 and 2 leave 8 seconds between launches, so the second one"
Write-Host "  always finds a window already built. This case starts both at once,"
Write-Host "  which is what double-clicking the icon twice does: the loser claims"
Write-Host "  the mutex before the winner has created its window."
Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 3

$a = Start-Process -FilePath $Exe -PassThru
$b = Start-Process -FilePath $Exe -PassThru   # no gap -- that is the point
Start-Sleep -Seconds 15

$n = Count-Apps
$hwnd3 = [T.Si]::FindWindow([IntPtr]::Zero, "Radio Transcriber")
$visible = if ($hwnd3 -ne 0) { [T.Si]::IsWindowVisible($hwnd3) } else { $false }
$fg = [T.Si]::GetForegroundWindow()
Write-Host ("  surviving process(es): {0}" -f $n)
Write-Host ("  window found : {0}" -f $hwnd3)
Write-Host ("  window visible : {0}" -f $visible)
Write-Host ("  window in front: {0}" -f ($fg -eq $hwnd3))
Write-Host ("  {0}" -f $(if ($n -eq 1 -and $hwnd3 -ne 0 -and $visible -and $fg -eq $hwnd3) { "PASS" } else { "FAIL" }))

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
