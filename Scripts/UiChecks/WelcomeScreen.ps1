# Runtime check: every button, combo box, check box and switch on the first-run welcome screen has an accessible name,
# and "Get started" closes the screen.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\WelcomeScreen.txt, screenshot welcome-screen.png
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$A = [System.Windows.Automation.AutomationElement]
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
Reset-SxApp -ConfigJson '{"ShowStartScreen": true}'
$p = Start-SxApp @('-portable', '-silent')
try {
    $start = Wait-SxButton $p 'Get started' 30
    if (-not $start) { throw 'Get started button not found' }
    $win = Get-SxWindows $p | Where-Object { $_.Title -eq 'Welcome to ShareX' } | Select-Object -First 1
    [void](Save-SxWindow $win 'welcome-screen')
    $controls = @($A::FromHandle($win.Handle).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $_.Current.ControlType.ProgrammaticName -match 'Button|ComboBox|CheckBox' -and $_.Current.Name -notin 'Minimize', 'Maximize', 'Close' })
    $unnamed = @($controls | Where-Object { -not $_.Current.Name -or $_.Current.Name -like 'Avalonia.*' })
    Check 'every control has a name' ($unnamed.Count -eq 0) "controls: $(($controls | ForEach-Object { $_.Current.Name }) -join ' | '); unnamed: $($unnamed.Count)"
    Invoke-SxButton $start
    Start-Sleep -Seconds 2
    Check 'Get started closes the screen' ($null -eq (Get-SxWindows $p | Where-Object { $_.Title -eq 'Welcome to ShareX' })) ''
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(10000) }
}

$reportPath = Join-Path $Out 'WelcomeScreen.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
