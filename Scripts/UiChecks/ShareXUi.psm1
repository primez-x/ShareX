# Helpers to drive the ShareX Debug build in an isolated portable profile and inspect windows.
# Build first: dotnet build ShareX/ShareX.csproj -c Debug -p:Platform=x64. The profile lives in %LOCALAPPDATA%\Temp\sharex-e2e; screenshots go to its ui folder.
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class SxWin {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public static List<IntPtr> For(uint pid) {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string Title(IntPtr h) { var s = new System.Text.StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
}
'@
[void][SxWin]::SetProcessDPIAware()

$script:Root = Join-Path $env:LOCALAPPDATA 'Temp\sharex-e2e'
$script:App = Join-Path $script:Root 'app'
$script:Profile = Join-Path $script:App 'ShareX'
$script:Out = Join-Path $script:Root 'ui'

function Reset-SxApp([string]$Repo = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent), [string]$ConfigJson = '{"ShowStartScreen": false}') {
    if (Test-Path $script:Profile) { Remove-Item -Recurse -Force $script:Profile }
    New-Item -ItemType Directory -Force $script:App, $script:Profile, $script:Out | Out-Null
    Copy-Item (Join-Path $Repo 'ShareX\bin\Debug\win-x64\*') $script:App -Recurse -Force
    # Pre-answer the one-time Print Screen question, so the question does not block unattended checks.
    # Mark Win+Shift+S as added, so the test copy does not take Win+Shift+S from the user. Checks that need the shortcut set the value to false.
    $config = $ConfigJson | ConvertFrom-Json
    $config | Add-Member -NotePropertyName PrintScreenKeyQuestionAsked -NotePropertyValue $true -Force
    if ($null -eq $config.SnippingToolHotkeyAdded) { $config | Add-Member -NotePropertyName SnippingToolHotkeyAdded -NotePropertyValue $true }
    # Mark the preview edit defaults as applied, so a seeded DefaultTaskSettings stays as seeded. PreviewEdit.ps1 sets the value to false.
    if ($null -eq $config.PreviewEditDefaultsApplied) { $config | Add-Member -NotePropertyName PreviewEditDefaultsApplied -NotePropertyValue $true }
    # Keep the capture panel closed unless a check asks for the panel, so the panel does not cover other windows. CapturePanel.ps1 sets the value to true.
    if ($null -eq $config.CapturePanelRunAtStartup) { $config | Add-Member -NotePropertyName CapturePanelRunAtStartup -NotePropertyValue $false }
    # Skip the first-run icon pack question, so the question does not block unattended checks.
    $config | Add-Member -NotePropertyName ShowIconPackPrompt -NotePropertyValue $false -Force
    [IO.File]::WriteAllText((Join-Path $script:Profile 'ApplicationConfig.json'), ($config | ConvertTo-Json -Depth 10))
    # No hotkeys by default: a running ShareX already owns Print Screen, and a clash opens a blocking warning. Checks that need hotkeys write their own.
    [IO.File]::WriteAllText((Join-Path $script:Profile 'HotkeysConfig.json'), '{"Hotkeys": []}')
}

function Start-SxApp([string[]]$Arguments = @('-portable')) {
    # -multi keeps the test app separate. Without -multi a running ShareX receives the arguments and runs them on the real profile.
    if ($Arguments -notcontains '-multi') { $Arguments += '-multi' }
    Start-Process -FilePath (Join-Path $script:App 'ShareX.exe') -ArgumentList $Arguments -WorkingDirectory $script:App -PassThru
}

function Get-SxWindows($Process) {
    foreach ($h in [SxWin]::For([uint32]$Process.Id)) {
        $r = New-Object SxWin+RECT
        [void][SxWin]::GetWindowRect($h, [ref]$r)
        [pscustomobject]@{ Handle = $h; Title = [SxWin]::Title($h); Left = $r.L; Top = $r.T; Width = $r.R - $r.L; Height = $r.B - $r.T }
    }
}

function Save-SxWindow($Window, [string]$Name) {
    $bmp = New-Object System.Drawing.Bitmap $Window.Width, $Window.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][SxWin]::PrintWindow($Window.Handle, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    $file = Join-Path $script:Out "$Name.png"
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $file
}

function Get-SxButtons($Process) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $Process.Id)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    # A window that opens or closes during the search can make UI Automation fail. The callers wait and search again.
    try { [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) }
    catch [System.Runtime.InteropServices.COMException] { @() }
}

function Wait-SxButton($Process, [string]$Name, [int]$TimeoutSec = 20) {
    for ($t = 0; $t -lt $TimeoutSec * 2; $t++) {
        $b = Get-SxButtons $Process | Where-Object { $_.Current.Name -eq $Name } | Select-Object -First 1
        if ($b) { return $b }
        Start-Sleep -Milliseconds 500
    }
    $null
}

function Wait-SxLog([string]$Pattern, [int]$TimeoutSec = 30) {
    for ($t = 0; $t -lt $TimeoutSec * 2; $t++) {
        $log = (Get-ChildItem (Join-Path $script:Profile 'Logs') -Filter *.txt -Recurse -ErrorAction SilentlyContinue | Get-Content -Raw) -join "`n"
        if ($log -match $Pattern) { return $true }
        Start-Sleep -Milliseconds 500
    }
    $false
}

# Opens Settings from the library toolbar of the main window and selects a page, for example 'Shortcuts'. Start the app without -silent, so the main window shows.
function Open-SxSettings($Process, [string]$Page = 'General') {
    $nav = Wait-SxButton $Process 'Settings' 30
    if (-not $nav) { throw 'Settings button not found in the main window' }
    Invoke-SxButton $nav
    $win = $null
    for ($t = 0; $t -lt 20 -and -not $win; $t++) {
        Start-Sleep -Milliseconds 500
        $win = Get-SxWindows $Process | Where-Object { $_.Title -eq 'ShareX - Settings' } | Select-Object -First 1
    }
    if (-not $win) { throw 'Settings window did not open' }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($win.Handle)
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TreeItem)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Page)))
    $item = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $item) { throw "Settings page '$Page' not found" }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 800
    $win
}

function Close-SxWindow($Window) {
    [System.Windows.Automation.AutomationElement]::FromHandle($Window.Handle).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
}

function Invoke-SxButton($Element) {
    $pattern = $null
    if ($Element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
    else { $Element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
}

Export-ModuleMember -Function * -Variable Root, App, Profile, Out
