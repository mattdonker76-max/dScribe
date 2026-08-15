# Closing the app while monitoring must not crash, and must close the database.
#
# Found from crash.log rather than from testing: two entries, both
# RPC_E_WRONG_THREAD, both from MonitoringService.Stop reaching
# DashboardPage.UpdateButtons. Stop runs StopAsync on a threadpool thread and
# StateChanged fires synchronously on it, so an unmarshalled subscriber touches
# UI from the wrong thread and the process dies during shutdown.
#
# It matters beyond the crash. The window's Closed handler calls Stop before
# Database.Dispose, so the exception skips the database close entirely -- and
# it took two recordings with it, quarantined because they were mid-decode when
# the app tore itself down.
#
# Conditions: monitoring running, Dashboard the active page (the only
# unmarshalled subscriber, and it only subscribes while navigated to), and a
# real exit rather than a hide to tray.
#
# BACKS UP AND RESTORES settings.json. It sets minimizeToTray off so the close
# button really closes.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -MemberDefinition @"
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(IntPtr c, string n);
[DllImport("user32.dll")] public static extern IntPtr PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
"@ -Name Cw -Namespace K -ErrorAction SilentlyContinue
[K.Cw]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

$appData     = Join-Path $env:LOCALAPPDATA "RadioTranscriber"
$settings    = Join-Path $appData "settings.json"
$crashLog    = Join-Path $appData "crash.log"
$wal         = Join-Path $appData "transcriptions.db-wal"
$backup      = "$settings.close-test-backup"

function CrashCount {
    if (-not (Test-Path $crashLog)) { return 0 }
    ([regex]::Matches((Get-Content $crashLog -Raw), '=====\s+\d{4}-\d{2}-\d{2}')).Count
}

Copy-Item $settings $backup -Force
$before = CrashCount
Write-Host "crash.log entries before: $before"

try {
    # The close button must really close, not hide to the notification area.
    $j = Get-Content $settings -Raw | ConvertFrom-Json
    $j.minimizeToTray = $false
    $j | ConvertTo-Json -Depth 10 | Set-Content $settings -Encoding utf8

    Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2

    $proc = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds 10

    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
    $win = $AE::RootElement.FindFirst($TS::Children, $cond)
    if (-not $win) { Write-Host "FAIL: no window"; return }

    function ByName($n) { $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $n); $win.FindFirst($TS::Descendants, $c) }
    function ById($n)   { $c = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $n); $win.FindFirst($TS::Descendants, $c) }

    # The Dashboard is where the unmarshalled subscriber lives, and it only
    # subscribes while it is the page on screen.
    $start = ByName "Start monitoring"
    if (-not $start) { Write-Host "FAIL: no Start button"; return }
    $start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

    $running = $false
    for ($i = 0; $i -lt 40 -and -not $running; $i++) {
        Start-Sleep -Milliseconds 500
        if ((ById "StatusText").Current.Name -like "Monitoring*") { $running = $true }
    }
    Write-Host ("monitoring started: {0}" -f $running)
    if (-not $running) { Write-Host "FAIL: monitoring never started"; return }

    # Let a clip or two go through, so the teardown has real work to wait for.
    Start-Sleep -Seconds 6

    Write-Host "closing the window while monitoring..."
    $hwnd = [K.Cw]::FindWindow([IntPtr]::Zero, "dScribe")
    [K.Cw]::PostMessage($hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # WM_CLOSE

    $exited = $proc.WaitForExit(90000)
    Start-Sleep -Seconds 2

    $after = CrashCount
    $walSize = if (Test-Path $wal) { (Get-Item $wal).Length } else { 0 }

    Write-Host ""
    Write-Host ("  process exited cleanly : {0}" -f $exited)
    Write-Host ("  crash.log entries after: {0}  (was {1})" -f $after, $before)
    Write-Host ("  write-ahead log left   : {0:N0} bytes" -f $walSize)

    # A clean SQLite close checkpoints and removes the WAL. One left behind with
    # content means Database.Dispose never ran.
    $noCrash = $after -eq $before
    $dbClosed = $walSize -eq 0

    Write-Host ""
    Write-Host ("  no crash on close   : {0}" -f $(if ($noCrash) { "PASS" } else { "FAIL" }))
    Write-Host ("  database closed     : {0}" -f $(if ($dbClosed) { "PASS" } else { "FAIL" }))

    if (-not $noCrash) {
        Write-Host ""
        Write-Host "  newest crash entry:"
        $text = Get-Content $crashLog -Raw
        $last = ($text -split '=====')[-1]
        ($last -split "`n" | Select-Object -First 8) | ForEach-Object { "    " + $_.Trim() }
    }
}
finally {
    Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
    Copy-Item $backup $settings -Force
    Remove-Item $backup -Force -ErrorAction SilentlyContinue
    Write-Host ""
    Write-Host "settings.json restored."
}
