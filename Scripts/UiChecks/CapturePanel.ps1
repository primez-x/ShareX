# Runtime check: capture panel buttons, position, themes, hiding during capture and while the editor is open.
# The capture contains screen content, so the script deletes the capture afterwards.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\CapturePanel.txt, screenshots panel-dark.png and panel-light.png
# SilentRun keeps the main window in the tray. The -silent argument would also keep the capture panel closed.
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Find-Panel($p) { Get-SxWindows $p | Where-Object { $_.Title -like '*Capture panel*' } | Select-Object -First 1 }
Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }

# Dark theme run. The panel hides while the editor is open, so this run turns on "Open the editor after capture".
# The capture only saves a file, so the clipboard of the user stays unchanged.
Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "SilentRun": true, "CapturePanelRunAtStartup": true, "DefaultTaskSettings": {"OpenEditorAfterCapture": true, "AfterCaptureJob": "SaveImageToFile"}}'
$p = Start-SxApp @('-portable')
try {
    $region = Wait-SxButton $p 'Region' 30
    if (-not $region) { throw 'Region button not found' }
    Start-Sleep -Seconds 1
    $names = @(Get-SxButtons $p | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
    Check 'panel buttons have names' ((@('Region', 'Full screen', 'Scrolling', 'Video', 'GIF', 'Library', 'Settings', 'Close') | Where-Object { $names -notcontains $_ }).Count -eq 0) ($names -join ', ')

    $panel = Find-Panel $p
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $centerOffset = [math]::Abs(($panel.Left + $panel.Width / 2) - ($wa.Left + $wa.Width / 2))
    Check 'panel at top center of the primary screen' ($centerOffset -le 2 -and ($panel.Top - $wa.Top) -ge 0 -and ($panel.Top - $wa.Top) -le 30) "rect $($panel.Left),$($panel.Top) $($panel.Width)x$($panel.Height); center offset $centerOffset px"
    $panelShot = Save-SxWindow $panel 'panel-dark'

    # Full screen capture from the panel; the editor opens on the saved file.
    Invoke-SxButton (Wait-SxButton $p 'Full screen')
    [void](Wait-SxButton $p 'Done' 30)
    Check 'editor open' ($null -ne (Get-SxWindows $p | Where-Object { $_.Title -like '*Image Editor*' })) ''
    Check 'panel hidden while the editor is open' ($null -eq (Find-Panel $p)) ''

    $file = Get-ChildItem (Join-Path $Profile 'Screenshots') -Recurse -File | Select-Object -First 1
    $vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $cap = [System.Drawing.Bitmap]::FromFile($file.FullName)
    $ref = [System.Drawing.Bitmap]::FromFile($panelShot)
    $diff = 0; $n = 0
    for ($x = 4; $x -lt $panel.Width - 4; $x += 6) {
        for ($y = 4; $y -lt $panel.Height - 4; $y += 6) {
            $a = $cap.GetPixel($panel.Left - $vs.Left + $x, $panel.Top - $vs.Top + $y); $b = $ref.GetPixel($x, $y)
            $diff += [math]::Abs($a.R - $b.R) + [math]::Abs($a.G - $b.G) + [math]::Abs($a.B - $b.B); $n++
        }
    }
    $cap.Dispose(); $ref.Dispose()
    $meanDiff = [math]::Round($diff / $n / 3, 1)
    Check 'panel not in the capture' ($meanDiff -gt 15) "mean pixel difference at the panel position: $meanDiff (near 0 means the panel was captured)"

    # Close the editor; the panel returns.
    $closeInTask = Get-SxButtons $p | Where-Object { $_.Current.Name -eq 'Close' -and $_.Current.HelpText -like '*original*' } | Select-Object -First 1
    Invoke-SxButton $closeInTask
    Start-Sleep -Seconds 3
    Check 'panel back after the editor closes' ($null -ne (Find-Panel $p)) ''
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
    Remove-Item -Recurse -Force (Join-Path $Profile 'Screenshots') -ErrorAction SilentlyContinue
}

# Light theme run
Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "SilentRun": true, "CapturePanelRunAtStartup": true, "ThemeOptions": {"Theme": "Light"}}'
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'Region' 30)
    Start-Sleep -Seconds 1
    $light = Find-Panel $p
    Check 'panel shows in the light theme' ($null -ne $light) ''
    if ($light) { [void](Save-SxWindow $light 'panel-light') }
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}

$reportPath = Join-Path $Out 'CapturePanel.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
