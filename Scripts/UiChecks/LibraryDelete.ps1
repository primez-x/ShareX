# Delete from the library: the file goes, the card goes, the history row stays.
# "Don't remind me again" in the confirmation turns the confirmation off, so the next delete asks nothing.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\LibraryDelete.txt
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms
$A = [System.Windows.Automation.AutomationElement]
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-Rows([string]$FileName) {
    & python -I -c "import sqlite3,sys; print(sqlite3.connect(sys.argv[1]).execute('select count(*) from History where FileName=?', (sys.argv[2],)).fetchone()[0])" (Join-Path $Profile 'History.db') $FileName
}
# A modal dialog inside a UI Automation invoke blocks UI Automation, so press the Delete key on the focused card instead.
function Remove-Card($p, [string]$Name) {
    $card = Wait-SxButton $p $Name 10
    if (-not $card) { throw "card '$Name' not found" }
    Invoke-SxButton $card
    Start-Sleep -Seconds 1
    $card.SetFocus()
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('{DELETE}')
}

Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "CapturePanelRunAtStartup": false}'
& python -I (Join-Path $PSScriptRoot 'seed_library.py') $Profile 10
$first = 'Capture 010 screen.png'
$second = 'Capture 009 screen.png'
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'New capture' 30)
    Start-Sleep -Seconds 3

    Remove-Card $p $first
    $yes = Wait-SxButton $p 'Yes' 10
    Check 'delete asks for confirmation' ($null -ne $yes) ''
    if (-not $yes) { throw 'Confirmation Yes button not found' }
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, "Don't remind me again")))
    $remind = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    Check 'confirmation offers Don''t remind me again' ($null -ne $remind) ''
    if ($remind) { $remind.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
    Invoke-SxButton $yes
    Start-Sleep -Seconds 2
    Check 'file deleted' (-not (Test-Path (Join-Path $Profile "Screenshots\seed\$first"))) $first
    Check 'card removed' (-not (Wait-SxButton $p $first 2)) $first

    Remove-Card $p $second
    Check 'second delete asks nothing' (-not (Wait-SxButton $p 'Yes' 3)) ''
    Start-Sleep -Seconds 2
    Check 'second file deleted' (-not (Test-Path (Join-Path $Profile "Screenshots\seed\$second"))) $second
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}
Check 'history rows kept' ((Get-Rows $first) -eq '1' -and (Get-Rows $second) -eq '1') ''

# A deleted file stays out of the library after a restart.
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'New capture' 30)
    Start-Sleep -Seconds 3
    Check 'deleted cards stay gone after restart' (-not (Wait-SxButton $p $first 2) -and -not (Wait-SxButton $p $second 1)) ''
    Check 'other cards load after restart' ($null -ne (Wait-SxButton $p 'Capture 007 screen.png' 5)) ''
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}

$reportPath = Join-Path $Out 'LibraryDelete.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
