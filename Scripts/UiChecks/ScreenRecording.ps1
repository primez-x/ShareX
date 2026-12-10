# Runtime check: start and stop of the built-in screen recorder with the start/stop hotkeys.
# Test hotkeys: Ctrl+Alt+Shift+F5 = Start/Stop screen recording (MP4), Ctrl+Alt+Shift+F6 = Start/Stop screen recording (GIF).
# Session 1 keeps the default "Show recorder bar before recording": press 1 selects the region and opens the bar, press 2 starts the recording, press 3 stops the recording.
# Session 2 turns the bar off: press 1 selects the region and starts the recording, press 2 stops the recording.
# Each recording must stop within 3 s of the stop press, decode with ffmpeg without errors, and have the frame size of the selected region (400x300).
# The recordings contain screen content, so the script deletes the recordings afterwards.
# Report: %LOCALAPPDATA%\Temp\sharex-e2e\ui\ScreenRecording.txt
# -Repo selects the repository whose ShareX\bin\Debug build the check runs. -FFmpeg selects ffmpeg.exe; without -FFmpeg the script uses ffmpeg from PATH.
param([string]$Repo = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent), [string]$FFmpeg)
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SxRecInput {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static void MoveTo(int x, int y) { SetCursorPos(x, y); mouse_event(1, 0, 0, 0, UIntPtr.Zero); }
    public static void Drag(int x1, int y1, int x2, int y2) {
        MoveTo(x1, y1); System.Threading.Thread.Sleep(200);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        for (int i = 1; i <= 30; i++) { MoveTo(x1 + (x2 - x1) * i / 30, y1 + (y2 - y1) * i / 30); System.Threading.Thread.Sleep(15); }
        System.Threading.Thread.Sleep(150);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
    }
    // Ctrl+Alt+Shift+<key>: hotkeys that no other app uses. 0x74 = F5, 0x75 = F6.
    public static void Hotkey(byte key) {
        byte[] keys = { 0x11, 0x12, 0x10, key };
        foreach (byte k in keys) { keybd_event(k, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(30); }
        Array.Reverse(keys);
        foreach (byte k in keys) { keybd_event(k, 0, 2, UIntPtr.Zero); System.Threading.Thread.Sleep(30); }
    }
}
'@
# Per-monitor DPI awareness: every coordinate below is a physical pixel, the same as ShareX uses.
[void][SxRecInput]::SetProcessDpiAwarenessContext([IntPtr]-4)
Import-Module (Join-Path $PSScriptRoot 'ShareXUi.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms

$report = New-Object System.Collections.Generic.List[string]
function Check([string]$Name, [bool]$Ok, [string]$Detail) { $report.Add(("{0} {1} :: {2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $Detail)) }
function Get-Log { (Get-ChildItem (Join-Path $Profile 'Logs') -Filter *.txt -Recurse -ErrorAction SilentlyContinue | Get-Content -Raw) -join "`n" }
function Get-Recordings { @(Get-ChildItem (Join-Path $Profile 'Screenshots') -Recurse -File -ErrorAction SilentlyContinue) }
function Get-CompletedCount { ([regex]::Matches((Get-Log), 'Native screen recording completed')).Count }

if (-not $FFmpeg) { $FFmpeg = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source }
if (-not $FFmpeg -or -not (Test-Path $FFmpeg)) { 'FAIL: ffmpeg.exe not found. Put ffmpeg on PATH or pass -FFmpeg <path>.'; exit 1 }

# Runs ffmpeg and returns the exit code and the error output. A Process object keeps native error output away from the PowerShell error stream.
function Invoke-FFmpeg([string[]]$Arguments) {
    $info = New-Object System.Diagnostics.ProcessStartInfo $FFmpeg
    $info.Arguments = ($Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $info.UseShellExecute = $false; $info.RedirectStandardError = $true; $info.RedirectStandardOutput = $true; $info.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($info)
    $errorText = $process.StandardError.ReadToEndAsync()
    [void]$process.StandardOutput.ReadToEnd()
    $process.WaitForExit()
    [pscustomobject]@{ ExitCode = $process.ExitCode; Error = $errorText.Result }
}
function Get-VideoSize($File) {
    $probe = Invoke-FFmpeg @('-hide_banner', '-i', $File.FullName)
    $m = [regex]::Match($probe.Error, 'Video: [^\r\n]*?, (\d{2,5})x(\d{2,5})')
    if ($m.Success) { "$($m.Groups[1].Value)x$($m.Groups[2].Value)" } else { '?' }
}

$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
# The drag end pixel is part of the selection, so this drag selects 400x300. 400x300 is even, so the MP4 keeps the size.
$x1 = $screen.X + 200; $y1 = $screen.Y + 200; $x2 = $x1 + 399; $y2 = $y1 + 299
$expectedSize = '400x300'

# Runs one recording. With the bar, press 2 starts the recording; without the bar, the region selection starts the recording.
function Test-Recording([string]$Name, [byte]$Key, [string]$Extension, [bool]$ShowBar) {
    $completedBefore = Get-CompletedCount
    [SxRecInput]::MoveTo($screen.X + [int]($screen.Width / 2), $screen.Y + [int]($screen.Height / 2))
    [SxRecInput]::Hotkey($Key)
    $overlay = $null
    for ($t = 0; $t -lt 100 -and -not $overlay; $t++) { Start-Sleep -Milliseconds 100; $overlay = Get-SxWindows $recApp | Where-Object { $_.Title -eq 'Region capture' } | Select-Object -First 1 }
    Check "$Name press 1 opens the region selection" ([bool]$overlay) ''
    if (-not $overlay) { return $false }
    Start-Sleep -Milliseconds 800
    [SxRecInput]::Drag($x1, $y1, $x2, $y2)

    if ($ShowBar) {
        $record = Wait-SxButton $recApp 'Record' 15
        Check "$Name the recorder bar opens after the selection" ([bool]$record) ''
        if (-not $record) { return $false }
        # The bar waits for Record, so no recording runs yet.
        Start-Sleep -Seconds 2
        $early = Get-Recordings | Where-Object { $_.Name -like "*-recording-*" } | Select-Object -First 1
        Check "$Name press 1 does not start the recording while the bar is open" (-not $early) "$(if ($early) { $early.Name } else { 'no -recording- file' })"
        [SxRecInput]::Hotkey($Key)
    }

    # ShareX reserves the "<name>-recording-<guid>" output file when the recorder starts.
    $started = $null
    for ($t = 0; $t -lt 60 -and -not $started; $t++) { Start-Sleep -Milliseconds 250; $started = Get-Recordings | Where-Object { $_.Name -like "*-recording-*.$Extension" } | Select-Object -First 1 }
    Check "$Name press $(if ($ShowBar) { 2 } else { 1 }) starts the recording" ([bool]$started) "$(if ($started) { $started.Name } else { 'no -recording- file' })"
    if (-not $started) { return $false }

    Start-Sleep -Seconds 4
    Check "$Name recording still runs before the stop press" ((Get-CompletedCount) -eq $completedBefore) ''
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    [SxRecInput]::Hotkey($Key)
    while ($stopwatch.Elapsed.TotalSeconds -lt 15 -and (Get-CompletedCount) -eq $completedBefore) { Start-Sleep -Milliseconds 100 }
    $stopwatch.Stop()
    $stopped = (Get-CompletedCount) -gt $completedBefore
    # The time includes the file finish: the MP4 index or the GIF encode.
    Check "$Name stop press stops the recording within 3 s" ($stopped -and $stopwatch.Elapsed.TotalSeconds -le 3) "$(if ($stopped) { '{0:N1} s' -f $stopwatch.Elapsed.TotalSeconds } else { 'not stopped after 15 s' })"
    if (-not $stopped) { return $false }

    $file = $null
    for ($t = 0; $t -lt 40 -and -not $file; $t++) { Start-Sleep -Milliseconds 250; $file = Get-Recordings | Where-Object { $_.Extension -eq ".$Extension" -and $_.Name -notlike '*-recording-*' -and $_.LastWriteTimeUtc -ge $started.CreationTimeUtc } | Select-Object -First 1 }
    Check "$Name saves a .$Extension file" ([bool]$file) "$(if ($file) { "$($file.Name) $($file.Length) bytes" } else { 'no file' })"
    if (-not $file) { return $false }
    $decode = Invoke-FFmpeg @('-v', 'error', '-i', $file.FullName, '-f', 'null', '-')
    Check "$Name file decodes with ffmpeg" ($decode.ExitCode -eq 0 -and [string]::IsNullOrWhiteSpace($decode.Error)) "exit $($decode.ExitCode) $($decode.Error.Trim())"
    $size = Get-VideoSize $file
    Check "$Name frame size matches the selected region ($expectedSize)" ($size -eq $expectedSize) "frame size $size"
    Start-Sleep -Seconds 1
    $true
}

$sessions = @(
    [pscustomobject]@{ ShowBar = $true; Cases = @(@('MP4 with bar', 0x74, 'mp4'), @('GIF with bar', 0x75, 'gif')) },
    [pscustomobject]@{ ShowBar = $false; Cases = @(@('MP4 without bar', 0x74, 'mp4'), @('GIF without bar', 0x75, 'gif')) }
)
foreach ($session in $sessions) {
    # Save-only after capture tasks: no clipboard, no editor, no upload. Audio and camera off, so a missing device cannot block the recorder bar.
    $config = [ordered]@{
        ShowStartScreen = $false; ShowIconPackPrompt = $false; CapturePanelRunAtStartup = $false
        DefaultTaskSettings = [ordered]@{
            AfterCaptureJob = 'SaveImageToFile'; OpenEditorAfterCapture = $false
            CaptureSettings = [ordered]@{
                ScreenRecordUseNative = $true; ScreenRecordShowBar = $session.ShowBar; ScreenRecordFixedDuration = $false; ScreenRecordStartDelayEnabled = $false
                ScreenRecordSystemAudio = $false; ScreenRecordMicrophone = $false; ScreenRecordCamera = $false
            }
        }
    }
    Reset-SxApp -Repo $Repo -ConfigJson ($config | ConvertTo-Json -Depth 10)
    [IO.File]::WriteAllText((Join-Path $Profile 'HotkeysConfig.json'), '{"Hotkeys": [' +
        '{"HotkeyInfo": {"Hotkey": "F5, Shift, Control, Alt"}, "TaskSettings": {"Job": "ScreenRecorder"}},' +
        '{"HotkeyInfo": {"Hotkey": "F6, Shift, Control, Alt"}, "TaskSettings": {"Job": "ScreenRecorderGIF"}}]}')
    $recApp = Start-SxApp @('-portable', '-silent')
    try {
        for ($t = 0; $t -lt 60 -and ([regex]::Matches((Get-Log), 'Hotkey registered')).Count -lt 2; $t++) { Start-Sleep -Milliseconds 500 }
        Start-Sleep -Seconds 2
        for ($i = 0; $i -lt $session.Cases.Count; $i++) {
            $case = $session.Cases[$i]
            # After a failed case the app can still wait for a press, so the next presses would act one step off. Skip the rest of the session.
            if (-not (Test-Recording $case[0] ([byte]$case[1]) $case[2] $session.ShowBar)) {
                if ($i -lt $session.Cases.Count - 1) { Check "session bar=$($session.ShowBar) remaining cases" $false 'SKIPPED after a failed case' }
                break
            }
        }
        # Print every exception block with the stack, so a failure shows the throw site.
        $exceptions = [regex]::Matches((Get-Log), '(?m)^\S+ \S+ - Exception:[\s\S]*?(?=^\d{4}-\d{2}-\d{2} |\z)')
        Check "session bar=$($session.ShowBar) no exception in log" ($exceptions.Count -eq 0) (($exceptions | ForEach-Object { $_.Value.Trim() }) -join "`n")
    }
    finally {
        if (-not $recApp.HasExited) { $recApp.Kill(); $recApp.WaitForExit() }
        Remove-Item -Recurse -Force (Join-Path $Profile 'Screenshots') -ErrorAction SilentlyContinue
    }
}

$reportPath = Join-Path $Out 'ScreenRecording.txt'
$report | Set-Content -Encoding utf8 $reportPath
$report
"Report: $reportPath"
