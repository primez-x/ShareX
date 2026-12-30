# More menu, Capture options dropdown, the card menu with and without upload links, the Copy as submenu,
# and the Image history window on the shared gallery.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\LibraryMenus.txt, screenshots card-menu-links.png and image-history.png
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$A = [System.Windows.Automation.AutomationElement]
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-MenuElements($p) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)))
    @($A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}
function Get-MenuItems($p) { @(Get-MenuElements $p | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) }
# Esc closes one menu level. Esc with no menu open closes the main window, so press Esc only while a menu is open.
function Close-Menus { for ($i = 0; $i -lt 3 -and (Get-MenuElements $p).Count -gt 0; $i++) { [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Milliseconds 500 }; Start-Sleep -Milliseconds 500 }
# Shift+F10 opens the menu of the focused card, the same way a screen reader user opens the menu.
function Open-CardMenu($p, [string]$Name) {
    $card = Wait-SxButton $p $Name 10
    if (-not $card) { throw "card '$Name' not found" }
    Invoke-SxButton $card
    Start-Sleep -Milliseconds 500
    $card.SetFocus()
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
    Start-Sleep -Seconds 2
    Get-MenuItems $p
}
function Find-Main($p) { Get-SxWindows $p | Where-Object { $_.Title -like 'ShareX 2*' } | Sort-Object { $_.Width * $_.Height } -Descending | Select-Object -First 1 }

Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "CapturePanelRunAtStartup": false}'
& python -I (Join-Path $PSScriptRoot 'seed_library.py') $Profile 40
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'New capture' 30)
    Start-Sleep -Seconds 3

    Invoke-SxButton (Wait-SxButton $p 'More')
    Start-Sleep -Seconds 2
    $more = Get-MenuItems $p
    Check 'More menu' ($more -contains 'Image history...') ($more -join ', ')
    Close-Menus

    Invoke-SxButton (Wait-SxButton $p 'Capture options')
    Start-Sleep -Seconds 2
    $options = Get-MenuItems $p
    Check 'Capture options menu' ($options -contains 'Full screen') ($options -join ', ')
    Close-Menus

    # A local capture has no links, so the link actions stay hidden.
    $local = Open-CardMenu $p 'Capture 039 screen.png'
    Check 'card menu of a local capture' (($local -contains 'Edit') -and ($local -contains 'Copy') -and ($local -contains 'Copy as') -and
        -not ($local -contains 'Open link') -and -not ($local -contains 'Show QR code...')) ($local -join ', ')
    Close-Menus

    # The seeded newest capture has a URL, a thumbnail URL and a deletion URL.
    $links = Open-CardMenu $p 'Capture 040 screen.png'
    Check 'card menu of an uploaded capture' (($links -contains 'Open link') -and ($links -contains 'Show QR code...') -and
        ($links -contains 'Download selected URL')) ($links -join ', ')
    [void](Save-SxWindow (Find-Main $p) 'card-menu-links')
    $copyAs = Get-MenuElements $p | Where-Object { $_.Current.Name -eq 'Copy as' } | Select-Object -First 1
    if ($copyAs) {
        $copyAs.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Seconds 1
    }
    $copyItems = Get-MenuItems $p
    Check 'Copy as submenu' (($copyItems -contains 'URL') -and ($copyItems -contains 'HTML link') -and ($copyItems -contains 'Markdown link') -and
        ($copyItems -contains 'Deletion URL') -and ($copyItems -contains 'File name')) ($copyItems -join ', ')
    Close-Menus

    Invoke-SxButton (Wait-SxButton $p 'More')
    Start-Sleep -Seconds 2
    $history = Get-MenuElements $p | Where-Object { $_.Current.Name -eq 'Image history...' } | Select-Object -First 1
    if ($history) { $history.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep -Seconds 5
    $ih = Get-SxWindows $p | Where-Object { $_.Title -like '*Image history*' } | Select-Object -First 1
    Check 'Image history window opens' ($null -ne $ih) ''
    if ($ih) { [void](Save-SxWindow $ih 'image-history') }

    $log = (Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse | Get-Content -Raw) -join "`n"
    Check 'no exception in log' ($log -notmatch 'Exception:') ''
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}

$reportPath = Join-Path $Out 'LibraryMenus.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
