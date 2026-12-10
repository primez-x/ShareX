# Runtime check: the one-time Print Screen question, the Settings > Shortcuts notice and the hotkey migration.
# Turns the Windows Snipping Tool setting on for the test, answers "No", and restores the previous setting at the end. Needs Windows 11.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\PrintScreenKey.txt, screenshots printscreen-question.png and printscreen-shortcuts.png
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-Log { (Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse | Get-Content -Raw) -join "`n" }
# Print Screen can have only one owner, so this check cannot run while another ShareX (not the test copy) is running.
$otherShareX = Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*\Temp\sharex-e2e\app\*' }
if ($otherShareX) { "SKIPPED: close the running ShareX ($($otherShareX[0].Path)) first, because the running ShareX owns Print Screen."; return }
Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }

Reset-SxApp
# Leave the question unanswered and use the old default hotkeys (Ctrl+Print Screen region, Print Screen full screen).
[IO.File]::WriteAllText((Join-Path $Profile 'ApplicationConfig.json'), '{"ShowStartScreen": false, "ShowIconPackPrompt": false, "PrintScreenKeyQuestionAsked": false, "SnippingToolHotkeyAdded": true}')
[IO.File]::WriteAllText((Join-Path $Profile 'HotkeysConfig.json'), '{"Hotkeys": [
  {"HotkeyInfo": {"Hotkey": "PrintScreen, Control"}, "TaskSettings": {"Job": "RectangleRegion"}},
  {"HotkeyInfo": {"Hotkey": "PrintScreen"}, "TaskSettings": {"Job": "PrintScreen"}}]}')

$original = (Get-ItemProperty 'HKCU:\Control Panel\Keyboard' -Name PrintScreenKeyForSnippingEnabled -ErrorAction SilentlyContinue).PrintScreenKeyForSnippingEnabled
Set-ItemProperty 'HKCU:\Control Panel\Keyboard' -Name PrintScreenKeyForSnippingEnabled -Value 1 -Type DWord
try {
    $p = Start-SxApp @('-portable')
    $no = Wait-SxButton $p 'No' 30
    Check 'question shown' ($null -ne $no) ''
    if ($no) {
        $dialog = Get-SxWindows $p | Where-Object { $_.Width -lt 900 -and $_.Height -lt 600 } | Select-Object -First 1
        if ($dialog) { [void](Save-SxWindow $dialog 'printscreen-question') }
        Invoke-SxButton $no
    }
    Start-Sleep -Seconds 1
    $after = (Get-ItemProperty 'HKCU:\Control Panel\Keyboard' -Name PrintScreenKeyForSnippingEnabled).PrintScreenKeyForSnippingEnabled
    Check 'Windows setting unchanged after No' ($after -eq 1) "value: $after"

    # The old default keys are swapped on load: Print Screen selects a region, Ctrl+Print Screen captures the full screen.
    $log = Get-Log
    Check 'Print Screen selects a region' ($log -match 'Hotkey registered: Hotkey: Print Screen, .*Job: RectangleRegion') ''
    Check 'Ctrl+Print Screen captures the full screen' ($log -match 'Hotkey registered: Hotkey: Ctrl \+ Print Screen, .*Job: PrintScreen') ''

    # Settings > Shortcuts shows the notice while Windows owns Print Screen.
    $win = Open-SxSettings $p 'Shortcuts'
    Start-Sleep -Seconds 1
    Check 'Settings > Shortcuts notice button' ($null -ne (Wait-SxButton $p 'Use Print Screen for ShareX' 5)) ''
    [void](Save-SxWindow $win 'printscreen-shortcuts')
    Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000)
}
finally {
    if ($null -eq $original) { Remove-ItemProperty 'HKCU:\Control Panel\Keyboard' -Name PrintScreenKeyForSnippingEnabled -ErrorAction SilentlyContinue }
    else { Set-ItemProperty 'HKCU:\Control Panel\Keyboard' -Name PrintScreenKeyForSnippingEnabled -Value $original -Type DWord }
}

$reportPath = Join-Path $Out 'PrintScreenKey.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
