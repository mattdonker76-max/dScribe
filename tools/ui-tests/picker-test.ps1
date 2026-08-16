# ---------------------------------------------------------------------------
# picker-test.ps1
#
# Clicks every button in the app that should open a file or folder dialog and
# asserts one actually appeared. "The button does nothing" is the failure
# shape this catches -- it happened for real on 2026-08-16, when the old UWP
# pickers turned out to throw E_FAIL for any elevated process, with nothing on
# screen and only crash.log to say so.
#
# Deliberately run from an elevated shell if you have one: elevation is the
# case that used to fail. The App SDK pickers (Services/Pickers.cs) work at
# any elevation, so this test passing while elevated is the regression guard.
#
# A file dialog is a top-level window of class #32770. The assertion is that
# one appears system-wide after the click (the picker may be hosted out of
# process, so ownership is not checked), plus that crash.log did not grow.
# Each dialog is dismissed with WM_CLOSE before moving on.
#
# Exit code 0 = every picker opened. Non-zero = at least one did not.
# ---------------------------------------------------------------------------

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
[DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
'@ -Name Native -Namespace PickerTest

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$crashLog = Join-Path $env:LOCALAPPDATA "RadioTranscriber\crash.log"
$exe = Join-Path $PSScriptRoot "..\..\src\RadioTranscriber.App\bin\x64\Release\net9.0-windows10.0.19041.0\win-x64\RadioTranscriber.App.exe"

function Get-FileDialogs {
    $found = New-Object System.Collections.Generic.List[IntPtr]
    $cb = [PickerTest.Native+EnumProc]{ param($h, $l)
        if ([PickerTest.Native]::IsWindowVisible($h)) {
            $sb = New-Object System.Text.StringBuilder 64
            [PickerTest.Native]::GetClassName($h, $sb, 64) | Out-Null
            if ($sb.ToString() -eq "#32770") { $found.Add($h) }
        }
        $true
    }
    [PickerTest.Native]::EnumWindows($cb, [IntPtr]::Zero) | Out-Null
    return ,$found
}

function Find-ByName($root, $name) {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    $root.FindFirst($TS::Descendants, $c)
}

function Invoke-Nav($win, $page) {
    $item = Find-ByName $win $page
    if (-not $item) { throw "navigation item '$page' not found" }
    try { $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    catch { $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep -Seconds 3
}

# Clicks the button, waits for a #32770 to appear, closes it. Returns pass/fail.
function Test-Picker($win, $buttonName) {
    $button = Find-ByName $win $buttonName
    if (-not $button) { return [pscustomobject]@{ Button = $buttonName; Result = "FAIL (button not found)" } }

    $dialogsBefore = @(Get-FileDialogs)
    $crashBefore = if (Test-Path $crashLog) { (Get-Item $crashLog).Length } else { 0 }

    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

    # Poll rather than sleep once: dialogs usually appear within a second, but
    # the very first picker in a session warms up shell state and can take a few.
    $dialog = $null
    foreach ($i in 1..16) {
        Start-Sleep -Milliseconds 500
        $new = @(Get-FileDialogs) | Where-Object { $_ -notin $dialogsBefore }
        if ($new) { $dialog = $new[0]; break }
    }

    $crashAfter = if (Test-Path $crashLog) { (Get-Item $crashLog).Length } else { 0 }
    $crashGrew = $crashAfter - $crashBefore

    if ($dialog) {
        [PickerTest.Native]::PostMessage($dialog, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null  # WM_CLOSE
        Start-Sleep -Seconds 1
    }

    $ok = ($null -ne $dialog) -and ($crashGrew -eq 0)
    $detail = if ($null -eq $dialog) { "no dialog appeared" } elseif ($crashGrew -gt 0) { "dialog opened but crash.log grew by $crashGrew" } else { "dialog opened" }
    return [pscustomobject]@{ Button = $buttonName; Result = $(if ($ok) { "PASS" } else { "FAIL ($detail)" }) }
}

# --- Launch -----------------------------------------------------------------

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 10

$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
$win = $AE::RootElement.FindFirst($TS::Children, $cond)
if (-not $win) { Write-Host "FATAL: app window not found"; exit 2 }

# --- Every picker button in the app -----------------------------------------

$results = @()

Invoke-Nav $win "Transcribe Files"
$results += Test-Picker $win "Choose files..."

Invoke-Nav $win "Settings"
foreach ($name in @(
    "Browse...",
    "Change folder...",
    "Import talkgroups (.xlsx)",
    "Import radio IDs (.xlsx)",
    "Import history (.json)",
    "Export unit logbook (.csv)",
    "Import unit logbook (.csv)",
    "Export backup...",
    "Import backup..."
)) {
    $results += Test-Picker $win $name
}

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force

# --- Report -----------------------------------------------------------------

Write-Host ""
$results | ForEach-Object { Write-Host ("  {0,-30} {1}" -f $_.Button, $_.Result) }
$failed = @($results | Where-Object { $_.Result -ne "PASS" })
Write-Host ""
Write-Host ("{0}/{1} pickers opened a dialog" -f ($results.Count - $failed.Count), $results.Count)
exit $failed.Count
