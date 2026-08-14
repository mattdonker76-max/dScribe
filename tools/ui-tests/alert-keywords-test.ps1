# Checks that the alert keyword editor on the Settings page actually writes
# alerts_config.json.
#
# The Core round trip is covered separately; what only a running app can show is
# that the editor is wired to it at all. Before this feature the app had a
# loader with nothing that ever wrote the file, and a label on the Alerts page
# claiming keywords were configurable when no such UI existed -- so "the code
# looks right" is not worth much here.
#
# BACKS UP AND RESTORES alerts_config.json.

param(
    [string]$Exe = "C:\_RadiotoWeb\transcriber-cs\src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe"
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -MemberDefinition @"
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
"@ -Name Dpi2 -Namespace K -ErrorAction SilentlyContinue
[K.Dpi2]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$config = Join-Path $env:LOCALAPPDATA "RadioTranscriber\alerts_config.json"
$backup = $config + ".keyword-test-backup"

$hadConfig = Test-Path $config
if ($hadConfig) { Copy-Item $config $backup -Force }

function Find-By-Id($root, $id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    return $root.FindFirst($TS::Descendants, $cond)
}

function Find-By-Name($root, $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $root.FindFirst($TS::Descendants, $cond)
}

Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

# Start from a known state: no config file means the starter list is in force.
if (Test-Path $config) { Remove-Item $config -Force }

$proc = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 9

try {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
    $win = $null
    for ($i = 0; $i -lt 20 -and -not $win; $i++) {
        $win = $AE::RootElement.FindFirst($TS::Children, $cond)
        if (-not $win) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $win) { Write-Host "FAIL: no window"; return }

    Write-Host "=== Navigate to Settings ==="
    $nav = Find-By-Name $win "Settings"
    if (-not $nav) { Write-Host "  FAIL: no Settings nav item"; return }
    try { $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    catch { $nav.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep -Seconds 4

    Write-Host "=== The editor exists ==="
    $box = Find-By-Id $win "NewKeywordBox"
    $count = Find-By-Id $win "KeywordCountText"

    # Look for an actual rendered row, not for the ItemsControl. A plain
    # ItemsControl gets no UI Automation peer -- it lays out a panel rather than
    # being a control in its own right -- so searching for its AutomationId
    # finds nothing whether or not the list rendered. Asking for a keyword from
    # the starter list tests the thing that matters: that rows are on screen.
    $row = Find-By-Name $win "shots fired"

    Write-Host ("  keyword text box   : {0}" -f $(if ($box) { "found" } else { "MISSING" }))
    Write-Host ("  a starter row shown: {0}" -f $(if ($row) { "found 'shots fired'" } else { "MISSING" }))
    if ($count) { Write-Host ("  summary says       : {0}" -f $count.Current.Name) }
    Write-Host ("  {0}" -f $(if ($box -and $row) { "PASS" } else { "FAIL" }))
    if (-not $box) { return }

    Write-Host ""
    Write-Host "=== Adding a keyword writes the file ==="
    Write-Host ("  config exists before: {0}" -f (Test-Path $config))

    $word = "unit test keyword"
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($word)
    Start-Sleep -Milliseconds 500

    $add = Find-By-Name $win "Add"
    if (-not $add) { Write-Host "  FAIL: no Add button"; return }
    $add.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 3

    if (-not (Test-Path $config)) {
        Write-Host "  FAIL - alerts_config.json was never written"
        return
    }

    $json = Get-Content $config -Raw | ConvertFrom-Json
    $found = $json.keywords | Where-Object { $_.keyword -eq $word }
    Write-Host ("  config written   : yes, {0} keywords" -f $json.keywords.Count)
    Write-Host ("  contains the new keyword: {0}" -f [bool]$found)
    if ($found) { Write-Host ("  saved priority   : {0}" -f $found.priority) }
    Write-Host ("  starter list kept: {0}" -f ($json.keywords.Count -gt 30))
    Write-Host ("  {0}" -f $(if ($found -and $json.keywords.Count -gt 30) { "PASS" } else { "FAIL" }))

    Write-Host ""
    Write-Host "=== The file stays Python-readable ==="
    $hasSound = $json.PSObject.Properties.Name -contains "sound_enabled"
    $hasNotif = $json.PSObject.Properties.Name -contains "notifications_enabled"
    $priorityIsText = $found -and $found.priority -is [string]
    Write-Host ("  sound_enabled present        : {0}" -f $hasSound)
    Write-Host ("  notifications_enabled present: {0}" -f $hasNotif)
    Write-Host ("  priority written as text     : {0}" -f $priorityIsText)
    Write-Host ("  {0}" -f $(if ($hasSound -and $hasNotif -and $priorityIsText) { "PASS" } else { "FAIL" }))
}
finally {
    Get-Process -Name "RadioTranscriber.App" -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($hadConfig) { Copy-Item $backup $config -Force; Remove-Item $backup -Force }
    elseif (Test-Path $config) { Remove-Item $config -Force }
    Write-Host ""
    Write-Host "alerts_config.json restored to how it was."
}
