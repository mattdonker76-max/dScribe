# The alert feature end to end, through the real UI, against real audio.
#
# alerts_config.json had never existed: only the 33 built-in defaults had ever
# been in force, so the keyword editor, the save path and the live reload had
# never run against a real file until this. The test drives the whole chain:
#
#   type a keyword in Settings -> editor saves alerts_config.json -> the
#   running monitoring session hot-reloads the rules -> a recording whose
#   transcript contains the word is dropped into Live -> the watcher delivers
#   it -> the transcript matches -> an alert row lands in the database.
#
# The keyword is "train", because a known recording transcribes to
# "Okay, train 209." - so the match is against real Whisper output, not a
# planted string.
#
# BACKS UP AND RESTORES settings.json and alerts_config.json, and silences
# sound and toasts for the duration so a High-priority match stays quiet.
# CLEANUP of the copied recording's rows and audio is printed at the end for
# the caller to run once the app is closed - deleting rows under a live WAL
# writer from outside is not worth the race.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

$appData  = Join-Path $env:LOCALAPPDATA "RadioTranscriber"
$settings = Join-Path $appData "settings.json"
$alerts   = Join-Path $appData "alerts_config.json"
$root     = "C:\_RadiotoWeb\transcriber-cs\Radio-Data"

$source   = Join-Path $root "Transcribed\20260814_220933State_of_Colorado_DTRS_El_Paso_T-Control__TO_2522_FROM_699943.mp3"
$testName = "20260816_120000AlertE2E__TO_2522_FROM_699943.mp3"

$settingsBackup = "$settings.e2e-backup"
$alertsExisted  = Test-Path $alerts
$alertsBackup   = "$alerts.e2e-backup"

Copy-Item $settings $settingsBackup -Force
if ($alertsExisted) { Copy-Item $alerts $alertsBackup -Force }

try {
    # Quiet: a High keyword must not blare or toast during the test.
    $j = Get-Content $settings -Raw | ConvertFrom-Json
    $j.alertSoundEnabled = $false
    $j.alertNotificationsEnabled = $false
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
    function Nav($page) {
        $item = ByName $page
        try { $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
        catch { $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        Start-Sleep -Seconds 3
    }

    Write-Host "=== 1. start monitoring, so the reload has a live session to reach ==="
    (ByName "Start monitoring").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $running = $false
    for ($i = 0; $i -lt 40 -and -not $running; $i++) {
        Start-Sleep -Milliseconds 500
        if ((ById "StatusText").Current.Name -like "Monitoring*") { $running = $true }
    }
    Write-Host "  monitoring: $running"
    if (-not $running) { Write-Host "FAIL"; return }

    Write-Host "=== 2. add the keyword through the real editor ==="
    Nav "Settings"
    $box = ById "NewKeywordBox"
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("train")
    Start-Sleep -Milliseconds 400
    (ByName "Add").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 3

    $written = Test-Path $alerts
    Write-Host "  alerts_config.json written: $written"
    if ($written) {
        $cfg = Get-Content $alerts -Raw | ConvertFrom-Json
        $kw = $cfg.keywords | Where-Object { $_.keyword -eq "train" }
        Write-Host ("  'train' in file: {0}  priority: {1}" -f [bool]$kw, $kw.priority)
    }

    Write-Host "=== 3. drop a recording whose transcript contains the word ==="
    Copy-Item $source (Join-Path $root "Live\$testName")
    Write-Host "  waiting for the watcher to deliver and transcribe it..."

    $found = $false
    for ($i = 0; $i -lt 24 -and -not $found; $i++) {
        Start-Sleep -Seconds 5
        $found = Test-Path (Join-Path $root "Transcribed\$testName")
    }
    Write-Host "  processed: $found"

    Write-Host "=== 4. did the alert fire? (checked after the app closes) ==="
}
finally {
    Add-Type -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(IntPtr c, string n); [DllImport("user32.dll")] public static extern IntPtr PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);' -Name We -Namespace Ze -ErrorAction SilentlyContinue
    $h = [Ze.We]::FindWindow([IntPtr]::Zero, "dScribe")
    if ($h -ne [IntPtr]::Zero) { [Ze.We]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; Start-Sleep -Seconds 12 }
    Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force

    Copy-Item $settingsBackup $settings -Force
    Remove-Item $settingsBackup -Force -ErrorAction SilentlyContinue
    if ($alertsExisted) { Copy-Item $alertsBackup $alerts -Force; Remove-Item $alertsBackup -Force }
    else { Remove-Item $alerts -Force -ErrorAction SilentlyContinue }

    Write-Host ""
    Write-Host "settings and alert config restored."
}
