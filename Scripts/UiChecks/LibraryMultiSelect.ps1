# Multi-select in the capture library: the selection state through UI Automation, Shift+arrow range select,
# Ctrl+A and Esc, the menu and preview of a multiple selection, Combine images, and delete of several files.
# The check uses UI Automation and keyboard input only. The check does not move the mouse.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\LibraryMultiSelect.txt, screenshots multiselect-*.png
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$A = [System.Windows.Automation.AutomationElement]
$SelectionItem = [System.Windows.Automation.SelectionItemPattern]::Pattern
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-Cards($p) { @(Get-SxButtons $p | Where-Object { $_.Current.Name -match '\.(png|txt)$' }) }
function Get-SelectedNames($p) {
    @(Get-Cards $p | Where-Object {
        $pattern = $null
        $_.TryGetCurrentPattern($SelectionItem, [ref]$pattern) -and $pattern.Current.IsSelected
    } | ForEach-Object { $_.Current.Name })
}
function Get-SelectionPattern($p, [string]$Name) {
    $card = Wait-SxButton $p $Name 10
    if (-not $card) { throw "card '$Name' not found" }
    $card.GetCurrentPattern($SelectionItem)
}
function Select-Cards($p, [string[]]$Names) {
    (Get-SelectionPattern $p $Names[0]).Select()
    foreach ($name in $Names | Select-Object -Skip 1) { (Get-SelectionPattern $p $name).AddToSelection() }
    Start-Sleep -Milliseconds 800
}
function Focus-Card($p, [string]$Name) { (Wait-SxButton $p $Name 10).SetFocus(); Start-Sleep -Milliseconds 500 }
function Send-Keys([string]$Keys) { [System.Windows.Forms.SendKeys]::SendWait($Keys); Start-Sleep -Milliseconds 700 }
function Get-MenuElements($p) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)))
    @($A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond))
}
function Get-MenuItems($p) { @(Get-MenuElements $p | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) }
# Esc closes one menu level. Esc with no menu open clears a multiple selection or closes the main window, so press Esc only while a menu is open.
function Close-Menus { for ($i = 0; $i -lt 3 -and (Get-MenuElements $p).Count -gt 0; $i++) { Send-Keys '{ESC}' } }
function Find-Text($p, [string]$Pattern) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
    @($A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) | Where-Object { $_.Current.Name -like $Pattern })
}
function Find-Main($p) { Get-SxWindows $p | Where-Object { $_.Title -like 'ShareX 2*' } | Sort-Object { $_.Width * $_.Height } -Descending | Select-Object -First 1 }
function Get-ImageSize([string]$Path) { $image = [System.Drawing.Image]::FromFile($Path); try { [pscustomobject]@{ Width = $image.Width; Height = $image.Height } } finally { $image.Dispose() } }
function Get-Rows([string]$FileName) {
    & python -I -c "import sqlite3,sys; print(sqlite3.connect(sys.argv[1]).execute('select count(*) from History where FileName=?', (sys.argv[2],)).fetchone()[0])" (Join-Path $Profile 'History.db') $FileName
}

Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "CapturePanelRunAtStartup": false, "DefaultTaskSettings": {"OpenEditorAfterCapture": false}}'
& python -I (Join-Path $PSScriptRoot 'seed_library.py') $Profile 12
$seed = Join-Path $Profile 'Screenshots\seed'
# Newest first: notes.txt, then Capture 012 down to Capture 001. Every seventh capture is named "invoice".
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'New capture' 30)
    Start-Sleep -Seconds 3
    $all = Get-Cards $p

    # Selection state through UI Automation
    Select-Cards $p @('Capture 012 screen.png')
    Check 'Select through UI Automation' ((Get-SelectedNames $p) -join ',' -eq 'Capture 012 screen.png') ((Get-SelectedNames $p) -join ', ')
    (Get-SelectionPattern $p 'Capture 010 screen.png').AddToSelection()
    Start-Sleep -Milliseconds 800
    Check 'AddToSelection adds a card' ((Get-SelectedNames $p).Count -eq 2) ((Get-SelectedNames $p) -join ', ')
    (Get-SelectionPattern $p 'Capture 010 screen.png').RemoveFromSelection()
    Start-Sleep -Milliseconds 800
    Check 'RemoveFromSelection removes a card' ((Get-SelectedNames $p).Count -eq 1) ((Get-SelectedNames $p) -join ', ')

    # Range select with Shift+Right from Capture 012
    Focus-Card $p 'Capture 012 screen.png'
    Send-Keys '+{RIGHT}'
    Send-Keys '+{RIGHT}'
    $range = Get-SelectedNames $p
    Check 'Shift+Right selects a range of 3' (($range.Count -eq 3) -and ($range -contains 'Capture 012 screen.png') -and ($range -contains 'Capture 011 screen.png') -and ($range -contains 'Capture 010 screen.png')) ($range -join ', ')
    Check 'preview shows the count' ((Find-Text $p '3 captures selected').Count -gt 0) ''
    [void](Save-SxWindow (Find-Main $p) 'multiselect-range')

    # Ctrl+A selects every card. Esc goes back to one card and keeps the window open.
    Send-Keys '^a'
    $everything = Get-SelectedNames $p
    Check 'Ctrl+A selects every card' ($everything.Count -eq $all.Count) "selected $($everything.Count) of $($all.Count)"
    # Esc with one selected card closes the window, so press Esc only while several cards are selected.
    if ($everything.Count -gt 1) {
        Send-Keys '{ESC}'
        Check 'Esc keeps one card' ((Get-SelectedNames $p).Count -eq 1) ((Get-SelectedNames $p) -join ', ')
    }
    else { Check 'Esc keeps one card' $false 'skipped: Ctrl+A did not select several cards' }
    Check 'Esc keeps the window open' ($null -ne (Find-Main $p)) ''

    # Two images: the menu and the preview offer the bulk actions and hide the single-item actions.
    $first = 'Capture 012 screen.png'; $second = 'Capture 011 screen.png'
    Select-Cards $p @($first, $second)
    Focus-Card $p $first
    Send-Keys '+{F10}'
    Start-Sleep -Seconds 1
    $menu = Get-MenuItems $p
    Check 'menu of two images offers bulk actions' (($menu -contains 'Combine images...') -and ($menu -contains 'Delete') -and ($menu -contains 'Copy file path') -and ($menu -contains 'Resize image...') -and ($menu -contains 'Edit in Photo editor...')) ($menu -join ', ')
    $single = @('Edit', 'Open', 'Share', 'Pin to screen', 'Open link', 'Show QR code...', 'Beautify image...', 'Analyze image...') | Where-Object { $menu -contains $_ }
    Check 'menu of two images hides single-item actions' ($single.Count -eq 0) ($single -join ', ')
    Close-Menus
    Check 'preview of two images hides Edit and Share' (-not (Wait-SxButton $p 'Edit' 2) -and -not (Wait-SxButton $p 'Share' 1)) ''
    [void](Save-SxWindow (Find-Main $p) 'multiselect-two')

    # Combine horizontally: one new image, as wide as both images together and as high as the higher image.
    $sizeA = Get-ImageSize (Join-Path $seed $first); $sizeB = Get-ImageSize (Join-Path $seed $second)
    $before = @(Get-ChildItem (Join-Path $Profile 'Screenshots') -Recurse -File -Filter *.png | Where-Object { $_.DirectoryName -ne $seed })
    $combine = Wait-SxButton $p 'Combine images...' 5
    Check 'preview of two images offers Combine images' ($null -ne $combine) ''
    if ($combine) { Invoke-SxButton $combine }
    Start-Sleep -Seconds 1
    $horizontal = Get-MenuElements $p | Where-Object { $_.Current.Name -eq 'Horizontally' } | Select-Object -First 1
    Check 'Combine images offers Horizontally' ($null -ne $horizontal) ((Get-MenuItems $p) -join ', ')
    if ($horizontal) { $horizontal.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    $new = @()
    for ($t = 0; $t -lt 30 -and $new.Count -eq 0; $t++) {
        Start-Sleep -Milliseconds 500
        $new = @(Get-ChildItem (Join-Path $Profile 'Screenshots') -Recurse -File -Filter *.png | Where-Object { $_.DirectoryName -ne $seed -and $before.FullName -notcontains $_.FullName })
    }
    Check 'Combine makes one new image' ($new.Count -eq 1) ($new.Name -join ', ')
    if ($new.Count -eq 1) {
        Start-Sleep -Seconds 1
        $c = Get-ImageSize $new[0].FullName
        $expected = "$($sizeA.Width + $sizeB.Width)x$([Math]::Max($sizeA.Height, $sizeB.Height))"
        Check 'combined size is the sum of the widths' ("$($c.Width)x$($c.Height)" -eq $expected) "got $($c.Width)x$($c.Height), expected $expected"
        Check 'combined image shows in the library' ($null -ne (Wait-SxButton $p $new[0].Name 10)) $new[0].Name
    }
    $log = (Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse | Get-Content -Raw) -join "`n"
    Check 'no exception in log' ($log -notmatch 'Exception:') ''

    # Delete three files with one confirmation. The history rows stay.
    # The three newest captures sit in the first rows, so UI Automation sees the cards.
    $targets = @('Capture 012 screen.png', 'Capture 011 screen.png', 'Capture 010 screen.png')
    Select-Cards $p $targets
    Focus-Card $p $targets[0]
    Send-Keys '{DELETE}'
    $yes = Wait-SxButton $p 'Yes' 10
    Check 'delete asks once for three files' (($null -ne $yes) -and ((Find-Text $p '*3 files*').Count -gt 0)) ''
    if ($yes) { Invoke-SxButton $yes }
    Start-Sleep -Seconds 2
    Check 'no second confirmation' (-not (Wait-SxButton $p 'Yes' 3)) ''
    $left = @($targets | Where-Object { Test-Path (Join-Path $seed $_) })
    Check 'three files deleted' ($left.Count -eq 0) ($left -join ', ')
    $cards = @($targets | Where-Object { Wait-SxButton $p $_ 1 })
    Check 'three cards removed' ($cards.Count -eq 0) ($cards -join ', ')
    Check 'other cards stay' ($null -ne (Wait-SxButton $p 'Capture 009 screen.png' 2)) ''
    [void](Save-SxWindow (Find-Main $p) 'multiselect-deleted')
}
catch { $report.Add("FAIL script stopped :: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)") }
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}
$rows = @($targets | Where-Object { (Get-Rows $_) -eq '1' })
Check 'history rows kept' ($rows.Count -eq 3) "rows kept: $($rows.Count)"

$reportPath = Join-Path $Out 'LibraryMultiSelect.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
