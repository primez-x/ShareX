# Runtime check: open Settings from the main window, screenshot each page, list the accessible names,
# and (Dark run) open every detailed settings window from the Advanced page.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\Settings-<Theme>.txt, screenshots settings-<theme>-<page>.png and old-<window>.png
param([ValidateSet('Dark', 'Light')][string]$Theme = 'Dark')
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }

Reset-SxApp -ConfigJson ('{"ShowStartScreen": false, "ThemeOptions": {"Theme": "' + $Theme + '"}}')
$p = Start-SxApp @('-portable')
try {
    $win = Open-SxSettings $p 'General'
    Check 'Settings window opens' ($null -ne $win) "$($win.Width)x$($win.Height)"

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($win.Handle)
    $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TreeItem)
    $items = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond))
    $names = @($items | ForEach-Object { $_.Current.Name })
    Check 'navigation items have names' (@($names | Where-Object { -not $_ }).Count -eq 0 -and $names.Count -ge 4) ($names -join ', ')

    foreach ($item in $items) {
        $name = $item.Current.Name
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        [void](Save-SxWindow $win ("settings-{0}-{1}" -f $Theme.ToLower(), ($name -replace '\W', '')))
        $all = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.IsOffscreen -eq $false -and $_.Current.ControlType.ProgrammaticName -match 'CheckBox|Button|ComboBox|Edit' })
        $unnamed = @($all | Where-Object { -not $_.Current.Name }).Count
        Check "[$name] every control has a name" ($unnamed -eq 0) "controls: $(($all | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Unique) -join ' | '); unnamed: $unnamed"
    }

    if ($Theme -eq 'Dark') {
        $advanced = $items | Where-Object { $_.Current.Name -eq 'Advanced' }
        $advanced.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        foreach ($b in 'All application settings...', 'All capture and task settings...', 'All shortcut settings...', 'Destination settings...') {
            $btn = Wait-SxButton $p $b 5
            Check "Advanced button: $b" ($null -ne $btn) ''
            if ($btn) { Invoke-SxButton $btn; Start-Sleep -Seconds 3 }
        }
        $titles = @(Get-SxWindows $p | ForEach-Object { $_.Title })
        foreach ($t in 'ShareX - Application settings', 'ShareX - Task settings', 'ShareX - Hotkey settings', 'ShareX - Destination settings') {
            Check "window opens: $t" ($titles -contains $t) ($titles -join ' | ')
        }
        foreach ($w in Get-SxWindows $p | Where-Object { $_.Title -match 'Application settings|Task settings|Hotkey settings|Destination settings' }) {
            [void](Save-SxWindow $w ("old-" + ($w.Title -replace '\W', '')))
        }
    }
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}

$reportPath = Join-Path $Out "Settings-$Theme.txt"
$report | Set-Content $reportPath
$report
"Report: $reportPath"
