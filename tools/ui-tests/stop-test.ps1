# Reproduces the Stop crash: start monitoring, wait until a clip is actually
# being transcribed, then press Stop.
#
# Waiting for a file to move out of Live is what makes this a real test -- the
# crash needed whisper to be mid-inference, so pressing Stop before the pipeline
# is busy would pass without proving anything.
#
# Clicks only Start and Stop on the Dashboard. Nothing destructive.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

$live = "C:\_RadiotoWeb\transcriber-cs\Radio-Data\Live"
$crashLog = "$env:LOCALAPPDATA\RadioTranscriber\crash.log"

$crashBefore = if (Test-Path $crashLog) { (Get-Item $crashLog).Length } else { 0 }
$liveBefore = (Get-ChildItem $live -File).Count
Write-Host ("before: Live has {0} files, crash.log is {1} bytes" -f $liveBefore, $crashBefore)

$proc = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 8

$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
$win = $null
for ($i = 0; $i -lt 20 -and -not $win; $i++) {
    $win = $AE::RootElement.FindFirst($TS::Children, $cond)
    if (-not $win) { Start-Sleep -Milliseconds 500 }
}
if (-not $win) { Write-Host "FAIL: no window"; exit 1 }

function Find-Button($name) {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $win.FindFirst($TS::Descendants, $c)
}

$start = Find-Button "Start monitoring"
if (-not $start) { Write-Host "FAIL: no Start button"; Stop-Process -Id $proc.Id -Force; exit 1 }

Write-Host "clicking Start monitoring"
$start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# Wait until several files have been through, not just one. One file could
# have moved for reasons other than a completed transcription; three means the
# pipeline is in steady state and a fourth is almost certainly mid-inference,
# which is the only state where the old code crashed.
$target = $liveBefore - 3
$busy = $false
for ($i = 0; $i -lt 150; $i++) {
    Start-Sleep -Seconds 2
    $now = (Get-ChildItem $live -File).Count
    if ($now -le $target) {
        Write-Host ("steady state: Live down to {0} files after {1}s" -f $now, ($i * 2))
        $busy = $true
        break
    }
}

if (-not $busy) {
    Write-Host "WARNING: pipeline never reached steady state; Stop is not being tested mid-clip"
}

# Straight into Stop, while the next clip is being processed.
$stop = Find-Button "Stop"
if (-not $stop) { Write-Host "FAIL: no Stop button"; Stop-Process -Id $proc.Id -Force; exit 1 }

Write-Host "clicking Stop"
$clickThrew = $false
try {
    $stop.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
} catch {
    # An exception inside the click handler comes back out through Invoke, so
    # this is the signal even when the app survives and writes nothing.
    $clickThrew = $true
    Write-Host ("Stop click THREW: {0}" -f $_.Exception.Message)
}

# The old code threw here, killing the process.
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 2
    if ($proc.HasExited) { break }
    $alive = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
    if (-not $alive) { break }
}

Start-Sleep -Seconds 3
$exited = $proc.HasExited
$crashAfter = if (Test-Path $crashLog) { (Get-Item $crashLog).Length } else { 0 }

Write-Host ""
Write-Host ("app exited        : {0}" -f $exited)
Write-Host ("crash.log grew    : {0} ({1} -> {2} bytes)" -f ($crashAfter -ne $crashBefore), $crashBefore, $crashAfter)
Write-Host ("Live now          : {0} files" -f (Get-ChildItem $live -File).Count)

Write-Host ("click threw       : {0}" -f $clickThrew)

if (-not $exited -and $crashAfter -eq $crashBefore -and -not $clickThrew) { Write-Host "RESULT: Stop is clean" }
else { Write-Host "RESULT: STILL BROKEN" }

if (-not $exited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
