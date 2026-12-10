# Runtime check: Print Screen reaches ShareX right after "Use Print Screen for ShareX", without a restart.
# Turns the Windows Snipping Tool setting on for the test, then uses the Settings > Shortcuts button to turn the setting off.
# Leaves the Windows setting off (value 0) at the end. Stop any other ShareX that uses Print Screen first.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\PrintScreenKeyTakeover.txt
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
# Print Screen can have only one owner, so this check cannot run while another ShareX (not the test copy) is running.
$otherShareX = Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*\Temp\sharex-e2e\app\*' }
if ($otherShareX) { "SKIPPED: close the running ShareX ($($otherShareX[0].Path)) first, because the running ShareX owns Print Screen."; return }
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class SxPrtSc { [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra); }
'@
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
$key = 'HKCU:\Control Panel\Keyboard'
function Press-PrintScreen { [SxPrtSc]::keybd_event(0x2C, 0x37, 1, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60; [SxPrtSc]::keybd_event(0x2C, 0x37, 3, [UIntPtr]::Zero) }
function Count-Triggers { @(Get-ChildItem (Join-Path $Profile 'Logs') -Recurse -File | Get-Content | Select-String 'Hotkey triggered').Count }

Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
Set-ItemProperty $key -Name PrintScreenKeyForSnippingEnabled -Value 1 -Type DWord
try {
    Reset-SxApp
    [IO.File]::WriteAllText((Join-Path $Profile 'HotkeysConfig.json'), '{"Hotkeys": [{"HotkeyInfo": {"Hotkey": "PrintScreen"}, "TaskSettings": {"Job": "RectangleRegion"}}]}')
    $p = Start-SxApp @('-portable')
    $win = Open-SxSettings $p 'Shortcuts'
    Start-Sleep -Seconds 1
    Invoke-SxButton (Wait-SxButton $p 'Use Print Screen for ShareX' 5)
    Start-Sleep -Seconds 1
    Close-SxWindow $win
    Start-Sleep -Seconds 2
    $value = (Get-ItemProperty $key).PrintScreenKeyForSnippingEnabled
    Check 'button turns the Windows setting off' ($value -eq 0) "value: $value"
    Press-PrintScreen; Start-Sleep -Seconds 2; [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Seconds 1
    Check 'Print Screen reaches ShareX without a restart' ((Count-Triggers) -ge 1) "triggers: $(Count-Triggers)"
    Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(10000)
}
finally {
    Set-ItemProperty $key -Name PrintScreenKeyForSnippingEnabled -Value 0 -Type DWord
}

$reportPath = Join-Path $Out 'PrintScreenKeyTakeover.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
