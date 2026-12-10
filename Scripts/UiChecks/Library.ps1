# Runtime check: library grid, search, filters, preview actions, image viewer from the preview, live update.
# The image viewer step clicks the preview with the mouse.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\Library-<Theme>.txt
param([ValidateSet('Dark', 'Light')][string]$Theme = 'Dark', [switch]$LiveUpdate)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class SxMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    public static void LeftClick(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
}
'@
$A = [System.Windows.Automation.AutomationElement]
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }

function Get-Cards($p) { @(Get-SxButtons $p | Where-Object { $_.Current.Name -match '\.(png|txt|jpg)$' } | ForEach-Object { $_.Current.Name }) }
function Find-Main($p) { Get-SxWindows $p | Where-Object { $_.Title -like 'ShareX 2*' -or $_.Title -eq 'ShareX' } | Sort-Object { $_.Width * $_.Height } -Descending | Select-Object -First 1 }

Reset-SxApp -ConfigJson ('{"ShowStartScreen": false, "CapturePanelRunAtStartup": false, "ThemeOptions": {"Theme": "' + $Theme + '"}}')
& python -I (Join-Path $PSScriptRoot 'seed_library.py') $Profile 130
$p = Start-SxApp @('-portable')
if (-not (Wait-SxButton $p 'New capture' 30)) { Stop-Process -Id $p.Id -Force; throw 'New capture not found' }
Start-Sleep -Seconds 4
$main = Find-Main $p
$cards = Get-Cards $p
Check 'cards shown' ($cards.Count -gt 0) "window '$($main.Title)' $($main.Width)x$($main.Height); cards realized: $($cards.Count); first: $($cards | Select-Object -First 3)"
Check 'newest first' ($cards[0] -eq 'notes.txt' -or $cards[0] -like 'Capture 130*') "first: $($cards[0])"
Check 'missing file hidden' (-not ($cards -contains 'gone.png')) ''
$missing = @('New capture','Capture options','More','Settings','All','Images','Videos','Other files' | Where-Object { -not (Wait-SxButton $p $_ 2) })
Check 'toolbar names present' ($missing.Count -eq 0) "missing: $($missing -join ', ')"
[void](Save-SxWindow $main "library-$($Theme.ToLower())")

# Select a card, then read the preview actions.
Invoke-SxButton (Wait-SxButton $p 'Capture 130 screen.png' 5)
Start-Sleep -Seconds 2
$actions = 'Edit', 'Open', 'Copy', 'Copy file path', 'Show in folder', 'Delete' | Where-Object { Wait-SxButton $p $_ 2 }
Check 'preview actions' (@($actions).Count -eq 6) ($actions -join ', ')
[void](Save-SxWindow $main "library-$($Theme.ToLower())-selected")

# A click on the preview opens the image viewer. The preview fills the top of the right pane, above the file name.
$edit = (Wait-SxButton $p 'Edit' 5).Current.BoundingRectangle
[SxMouse]::LeftClick([int](($edit.X + $main.Left + $main.Width) / 2), $main.Top + 280)
Start-Sleep -Seconds 3
$viewer = Get-SxWindows $p | Where-Object { $_.Title -eq 'ShareX - Image viewer' } | Select-Object -First 1
Check 'preview click opens the image viewer' ($null -ne $viewer) ''
if ($viewer) { [void](Save-SxWindow $viewer "library-$($Theme.ToLower())-viewer"); Close-SxWindow $viewer; Start-Sleep -Seconds 1 }

# Search
$editCond = New-Object System.Windows.Automation.AndCondition(
    (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
    (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'Search captures')))
$search = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCond)
$search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('INVOICE')
Start-Sleep -Seconds 2
$found = Get-Cards $p
Check "search 'INVOICE' shows only matches" ($found.Count -gt 0 -and @($found | Where-Object { $_ -notmatch 'invoice' }).Count -eq 0) "$($found.Count) cards"
[void](Save-SxWindow $main "library-$($Theme.ToLower())-search")
$search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
Start-Sleep -Seconds 2

# Filter
Invoke-SxButton (Wait-SxButton $p 'Other files')
Start-Sleep -Seconds 2
$other = @(Get-Cards $p)
Check "filter 'Other files' shows only notes.txt" (($other -join ',') -eq 'notes.txt') ($other -join ', ')
Invoke-SxButton (Wait-SxButton $p 'All')
Start-Sleep -Seconds 2

if ($LiveUpdate) {
    # Capture in the same app from Capture options > Full screen. The capture saves without the editor, so the card appears when the task ends.
    Invoke-SxButton (Wait-SxButton $p 'Capture options')
    Start-Sleep -Seconds 1
    $menuCond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'Full screen')))
    $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $menuCond).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 6
    $after = Get-Cards $p
    $new = $after | Where-Object { $_ -notmatch '^Capture \d{3}|notes\.txt' }
    Check 'live update adds the new capture' (@($new).Count -gt 0) ($new -join ', ')
}
Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000)
Get-ChildItem (Join-Path $Profile 'Screenshots') -Directory | Where-Object { $_.Name -ne 'seed' } | Remove-Item -Recurse -Force
Check 'no exception in log' ((Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse | Get-Content -Raw) -notmatch 'Exception:') ''

$reportPath = Join-Path $Out "Library-$Theme.txt"
$report | Set-Content $reportPath
$report
"Report: $reportPath"
