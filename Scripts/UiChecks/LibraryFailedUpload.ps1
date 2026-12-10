# A failed upload of a saved file shows as a failed task card, not as a plain history card.
# The upload goes to a shared folder account whose folder is under a file, so the folder cannot be made and the upload fails.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\LibraryFailedUpload.txt, screenshot library-failed-task.png
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }

Reset-SxApp -ConfigJson '{"ShowStartScreen": false, "CapturePanelRunAtStartup": false, "DefaultTaskSettings": {"ImageFileDestination": "SharedFolder", "FileDestination": "SharedFolder"}}'
& python -I (Join-Path $PSScriptRoot 'seed_library.py') $Profile 3
$brokenRoot = Join-Path $Profile 'Screenshots\seed\notes.txt\upload'
$uploaders = @{ LocalhostAccountList = @(@{ Name = 'Broken shared folder'; LocalhostRoot = $brokenRoot }) } | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText((Join-Path $Profile 'UploadersConfig.json'), $uploaders)
$name = 'Capture 002 screen.png'
$p = Start-SxApp @('-portable')
try {
    [void](Wait-SxButton $p 'New capture' 30)
    Start-Sleep -Seconds 3
    Invoke-SxButton (Wait-SxButton $p $name 10)
    Start-Sleep -Seconds 1
    $share = Wait-SxButton $p 'Share' 5
    Check 'selected card offers Share' ($null -ne $share) ''
    if (-not $share) { throw 'Share button not found' }
    Invoke-SxButton $share
    Start-Sleep -Seconds 8

    $cards = @(Get-SxButtons $p | Where-Object { $_.Current.Name -eq $name })
    Check 'one card for the file' ($cards.Count -eq 1) "cards: $($cards.Count)"
    Invoke-SxButton $cards[0]
    Start-Sleep -Seconds 1
    Check 'failed card offers Show errors' ($null -ne (Wait-SxButton $p 'Show errors...' 3)) ''
    $main = Get-SxWindows $p | Where-Object { $_.Title -like 'ShareX 2*' } | Sort-Object { $_.Width * $_.Height } -Descending | Select-Object -First 1
    [void](Save-SxWindow $main 'library-failed-task')
}
finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; [void]$p.WaitForExit(15000) }
}

$reportPath = Join-Path $Out 'LibraryFailedUpload.txt'
$report | Set-Content $reportPath
$report
"Report: $reportPath"
