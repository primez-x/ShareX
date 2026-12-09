# Runtime check: window and control detection during region capture, on the primary monitor.
# A click selects the smallest control under the cursor: the panel of a test window, and the page area of a real Chrome window.
# Ctrl+click selects the whole window, also when Ctrl goes down while the mouse stays still.
# Chrome runs with a throwaway profile, so the user's browser session stays untouched.
# The captures contain screen content, so the script deletes the captures afterwards.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\RegionWindowDetect.txt
# -Repo selects the repository whose ShareX\bin\Debug build the check runs.
param([string]$Repo = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class SxDetect {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out RECT r, int size);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static string Class(IntPtr h) { var s = new System.Text.StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static List<IntPtr> TopWindows(uint pid, string cls) {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h) && Class(h) == cls) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static List<IntPtr> Children(IntPtr parent) {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static RECT FrameBounds(IntPtr h) { RECT r; DwmGetWindowAttribute(h, 9, out r, 16); return r; }
    public static void BringToFront(IntPtr h) { SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 3); SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 3); }
    public static void MoveTo(int x, int y) { SetCursorPos(x, y); mouse_event(1, 0, 0, 0, UIntPtr.Zero); }
    public static void Click() { mouse_event(2, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    public static void Key(byte key, bool down) { keybd_event(key, 0, down ? 0u : 2u, UIntPtr.Zero); }
    // Ctrl+Alt+Shift+F9: a hotkey that no other app uses.
    public static void Hotkey() {
        byte[] keys = { 0x11, 0x12, 0x10, 0x78 };
        foreach (byte k in keys) { Key(k, true); System.Threading.Thread.Sleep(30); }
        Array.Reverse(keys);
        foreach (byte k in keys) { Key(k, false); System.Threading.Thread.Sleep(30); }
    }
}
'@
# Per-monitor DPI awareness: every coordinate below is a physical pixel, the same as ShareX uses.
[void][SxDetect]::SetProcessDpiAwarenessContext([IntPtr]-4)
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$screen = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-Log { (Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse -ErrorAction SilentlyContinue | Get-Content -Raw) -join "`n" }
function Get-Captures { @(Get-ChildItem (Join-Path $Profile 'Screenshots') -Recurse -File -ErrorAction SilentlyContinue) }
function Wait-Capture([int]$Before) {
    for ($t = 0; $t -lt 40; $t++) { $c = Get-Captures; if ($c.Count -gt $Before) { return $c | Sort-Object LastWriteTimeUtc | Select-Object -Last 1 }; Start-Sleep -Milliseconds 250 }
    $null
}
function Get-ImageSize($File) { $img = [System.Drawing.Image]::FromFile($File.FullName); try { "$($img.Width)x$($img.Height)" } finally { $img.Dispose() } }
function Get-Size($Rect) { "$($Rect.R - $Rect.L)x$($Rect.B - $Rect.T)" }
function Start-RegionCapture {
    # Press the hotkey like a user, because Windows lets a process take the foreground only after the process receives the input.
    [SxDetect]::MoveTo($screen.X + 20, $screen.Bottom - 20)
    [SxDetect]::Hotkey()
    for ($t = 0; $t -lt 100 -and -not (Get-SxWindows $app | Where-Object Title -eq 'Region capture'); $t++) { Start-Sleep -Milliseconds 50 }
    Start-Sleep -Milliseconds 800
}
# Starts a capture, points at (X, Y), and clicks. -Ctrl holds Ctrl during the move. -CtrlAfterHover presses Ctrl while the mouse stays still.
function Invoke-Capture([string]$Name, [int]$X, [int]$Y, [string]$Expected, [switch]$Ctrl, [switch]$CtrlAfterHover, [scriptblock]$Inspect) {
    Start-RegionCapture
    if ($Inspect) { & $Inspect }
    $before = (Get-Captures).Count
    if ($Ctrl) { [SxDetect]::Key(0x11, $true); Start-Sleep -Milliseconds 100 }
    [SxDetect]::MoveTo($X - 5, $Y - 5); Start-Sleep -Milliseconds 100
    [SxDetect]::MoveTo($X, $Y); Start-Sleep -Milliseconds 400
    if ($CtrlAfterHover) { [SxDetect]::Key(0x11, $true); Start-Sleep -Milliseconds 400 }
    [SxDetect]::Click()
    if ($Ctrl -or $CtrlAfterHover) { Start-Sleep -Milliseconds 50; [SxDetect]::Key(0x11, $false) }
    $file = Wait-Capture $before
    Check "$Name ($Expected)" ($file -and (Get-ImageSize $file) -eq $Expected) "$(if ($file) { "$($file.Name) $(Get-ImageSize $file)" } else { 'no capture' })"
    Start-Sleep -Milliseconds 700
}

$chromeExe = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe", "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
$chromeProfile = Join-Path $env:LOCALAPPDATA 'Temp\sharex-e2e\chrome-profile'

Reset-SxApp -Repo $Repo -ConfigJson '{"ShowStartScreen": false, "ShowIconPackPrompt": false, "CapturePanelRunAtStartup": false}'
[IO.File]::WriteAllText((Join-Path $Profile 'HotkeysConfig.json'), '{"Hotkeys": [{"HotkeyInfo": {"Hotkey": "F9, Shift, Control, Alt"}, "TaskSettings": {"Job": "RectangleRegion"}}]}')
$app = Start-SxApp @('-portable', '-silent')
$form = $null
try {
    for ($t = 0; $t -lt 60 -and (Get-Log) -notmatch 'Hotkey registered'; $t++) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Seconds 2

    # A test window in the right half of the primary monitor: 800x600 with a 500x300 panel.
    $form = New-Object System.Windows.Forms.Form
    $form.FormBorderStyle = 'None'; $form.StartPosition = 'Manual'; $form.ShowInTaskbar = $false
    $form.Bounds = New-Object System.Drawing.Rectangle(($screen.Right - 1000), ($screen.Y + 200), 800, 600)
    $panel = New-Object System.Windows.Forms.Panel
    $panel.BackColor = 'SteelBlue'; $panel.Bounds = New-Object System.Drawing.Rectangle(100, 100, 500, 300)
    $form.Controls.Add($panel)
    $form.Show(); [SxDetect]::BringToFront($form.Handle)
    [System.Windows.Forms.Application]::DoEvents()
    $p = New-Object SxDetect+RECT
    [void][SxDetect]::GetWindowRect($panel.Handle, [ref]$p)
    $px = $p.L + 50; $py = $p.T + 50

    Invoke-Capture 'click on a panel captures the panel' $px $py '500x300'
    Invoke-Capture 'Ctrl+click on a panel captures the whole window' $px $py '800x600' -Ctrl
    Invoke-Capture 'Ctrl pressed over a panel with a still mouse, then click, captures the whole window' $px $py '800x600' -CtrlAfterHover
    $form.Close(); $form = $null

    if (-not $chromeExe) { Check 'Chrome page area' $true 'SKIPPED: Chrome is not installed' }
    else {
        if (Test-Path $chromeProfile) { Remove-Item -Recurse -Force $chromeProfile }
        $chrome = Start-Process $chromeExe -PassThru -ArgumentList @("--user-data-dir=`"$chromeProfile`"", '--no-first-run', '--no-default-browser-check',
            '--window-position=100,150', '--window-size=1200,900', '"data:text/html,<body style=background:#b33><h1>ShareX detection check</h1>"')
        $window = [IntPtr]::Zero
        for ($t = 0; $t -lt 60 -and $window -eq [IntPtr]::Zero; $t++) {
            Start-Sleep -Milliseconds 500
            $window = [SxDetect]::TopWindows([uint32]$chrome.Id, 'Chrome_WidgetWin_1') | Select-Object -First 1
            if (-not $window) { $window = [IntPtr]::Zero }
        }
        Start-Sleep -Seconds 2
        [SxDetect]::BringToFront($window)
        Start-Sleep -Milliseconds 500
        $page = [SxDetect]::Children($window) | Where-Object { [SxDetect]::Class($_) -eq 'Chrome_RenderWidgetHostHWND' -and [SxDetect]::IsWindowVisible($_) } | Select-Object -First 1
        $pr = New-Object SxDetect+RECT
        [void][SxDetect]::GetWindowRect($page, [ref]$pr)
        $frame = [SxDetect]::FrameBounds($window)
        $cx = [int](($pr.L + $pr.R) / 2); $cy = [int](($pr.T + $pr.B) / 2)
        # The child windows of Chrome while the selection window is open: order, visibility, and size.
        $dump = {
            $lines = foreach ($h in [SxDetect]::Children($window)) {
                $r = New-Object SxDetect+RECT; [void][SxDetect]::GetWindowRect($h, [ref]$r)
                "$([SxDetect]::Class($h)) $(if ([SxDetect]::IsWindowVisible($h)) { 'visible' } else { 'hidden' }) $(Get-Size $r)@$($r.L),$($r.T)"
            }
            $report.Add("INFO Chrome child windows during capture :: $($lines -join '; ')")
        }
        Invoke-Capture 'click on the Chrome page captures the page area' $cx $cy (Get-Size $pr) -Inspect $dump
        Invoke-Capture 'Ctrl+click on the Chrome page captures the whole Chrome window' $cx $cy (Get-Size $frame) -Ctrl
    }
    Check 'no exception in log' ((Get-Log) -notmatch 'Exception:') ''
}
finally {
    if ($form) { $form.Close() }
    Get-CimInstance Win32_Process -Filter "Name = 'chrome.exe'" | Where-Object { $_.CommandLine -like "*sharex-e2e\chrome-profile*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-Process ShareX -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\Temp\sharex-e2e\app\*' } | Stop-Process -Force
    Start-Sleep -Seconds 1
    Remove-Item -Recurse -Force (Join-Path $Profile 'Screenshots'), $chromeProfile -ErrorAction SilentlyContinue
}

$reportPath = Join-Path $Out 'RegionWindowDetect.txt'
$report | Set-Content -Encoding utf8 $reportPath
$report
"Report: $reportPath"
