#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using Avalonia.Threading;
using ShareX.AvaloniaUI.Integration;
using ShareX.HelpersLib;
using ShareX.ImageEditor.Integration;
using ShareX.Platform;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.ScreenCaptureLib.Presentation.RegionCapture;

/// <summary>UI-thread boundary for the Avalonia region capture experience.</summary>
public static class RegionCaptureIntegration
{
    // A selection window that is built and not shown yet, so a capture does not wait for the window to build.
    private static RegionCaptureWindow? _spareWindow;

    /// <summary>Bounds of the last captured region, or of all regions when several were captured.</summary>
    public static Rectangle LastRegionRectangle { get; private set; }

    /// <summary>Screen rectangles of the last captured regions. Holds more than one item after a multi region capture.</summary>
    public static IReadOnlyList<Rectangle> LastRegionRectangles { get; private set; } = [];

    internal static void SetLastRegion(Rectangle bounds, IReadOnlyList<Rectangle> regions)
    {
        LastRegionRectangle = bounds;
        LastRegionRectangles = regions;
    }

    /// <summary>
    /// Shows region selection for a frozen screenshot. When <see cref="AvaloniaRegionCaptureRequest.CaptureMonitor"/> is
    /// set, every monitor gets its own window: the cursor moves freely between monitors, and only the window under the
    /// cursor redraws during a drag.
    /// </summary>
    public static Task<AvaloniaRegionCaptureResult?> CaptureAsync(AvaloniaRegionCaptureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            AvaloniaBootstrapper.EnsureInitialized();
        }
        catch (Exception ex)
        {
            DisposeRequest(request);
            return Task.FromException<AvaloniaRegionCaptureResult?>(ex);
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            return ShowWindowsAsync(request);
        }

        TaskCompletionSource<AvaloniaRegionCaptureResult?> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                completion.TrySetResult(await ShowWindowsAsync(request));
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        return completion.Task;
    }

    /// <summary>
    /// Builds a selection window while the app is idle. The next region capture shows this window, so the capture does not
    /// pay for JIT, XAML loading and styles. Must run on the UI thread.
    /// </summary>
    public static void WarmUp()
    {
        if (_spareWindow != null)
        {
            return;
        }

        try
        {
            AvaloniaBootstrapper.EnsureInitialized();
            _spareWindow = new RegionCaptureWindow();
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e, "Region capture warm-up failed.");
        }
    }

    private static async Task<AvaloniaRegionCaptureResult?> ShowWindowsAsync(AvaloniaRegionCaptureRequest request)
    {
        List<RegionCaptureWindow> windows = [];
        List<Task<AvaloniaRegionCaptureResult?>> captures = [];
        IReadOnlyList<SnapTarget>? snapTargets = null;

        // Every selection window, including the windows that open while detection runs. A selection window covers a whole
        // monitor, so a detected one would hide every control below, for example the page area of a browser.
        HashSet<long> overlayHandles = [];

        // Screenshots of the other monitors that no window owns yet.
        Queue<(Rectangle Bounds, Task<SKBitmap?> Screenshot)> otherMonitors = new();

        void Show(AvaloniaRegionCaptureRequest monitorRequest)
        {
            RegionCaptureWindow? window = _spareWindow;
            _spareWindow = null;

            try
            {
                window ??= new RegionCaptureWindow();

                if (window.TryGetPlatformHandle()?.Handle is IntPtr handle && handle != IntPtr.Zero)
                {
                    lock (overlayHandles)
                    {
                        overlayHandles.Add(handle.ToInt64());
                    }
                }

                window.OtherWindowKeepsKeyboard = () => windows.Any(other => other != window && other.KeepsKeyboard);
                window.SelectionStarted += (sender, e) =>
                {
                    foreach (RegionCaptureWindow other in windows.Where(other => other != sender))
                    {
                        other.ClearSelectionForOtherMonitor();
                    }
                };
                captures.Add(window.CaptureAsync(monitorRequest));
            }
            catch
            {
                window?.Close();
                DisposeRequest(monitorRequest);
                throw;
            }

            windows.Add(window);

            if (snapTargets != null)
            {
                window.SetSnapTargets(snapTargets);
            }
        }

        try
        {
            // Detect before a selection window takes the foreground. Chromium browsers remove the page area control
            // 30-500 ms after another window covers them, so a later detection misses the page.
            if (request.RegionCaptureOptions.DetectWindows)
            {
                _ = LoadSnapTargetsAsync(request.RegionCaptureOptions.DetectControls, overlayHandles, targets =>
                {
                    snapTargets = targets;
                    windows.ForEach(window => window.SetSnapTargets(targets));
                });
            }

            if (request.EnableAnnotations)
            {
                try
                {
                    ImageEditorIntegration.Initialize();
                }
                catch
                {
                    DisposeRequest(request);
                    throw;
                }
            }

            // Capture the other monitors off the UI thread while the first window opens. All monitors then show the same
            // moment, and a slow USB (DisplayLink) monitor does not delay the first window.
            if (request.CaptureMonitor is { } captureMonitor)
            {
                foreach (Rectangle bounds in DesktopScreen.AllScreens.Select(screen => screen.Bounds))
                {
                    if (bounds != request.ScreenBounds && bounds.Width > 0 && bounds.Height > 0)
                    {
                        otherMonitors.Enqueue((bounds, Task.Run(() => captureMonitor(bounds))));
                    }
                }
            }

            Show(request);
            LogFirstDraw(windows[0], request.StartTimestamp);

            while (otherMonitors.TryPeek(out (Rectangle Bounds, Task<SKBitmap?> Screenshot) monitor))
            {
                // Let the open windows draw before the next window takes the UI thread, so the monitor under the cursor
                // shows first and stays responsive while the other windows open.
                Task finished = Task.WhenAny(captures);
                await Task.WhenAny(WhenDrawnAsync(windows[^1]), finished);
                await Task.WhenAny(monitor.Screenshot, finished);

                // The user can finish or cancel before every monitor opens.
                if (captures.Any(capture => capture.IsCompleted))
                {
                    break;
                }

                otherMonitors.Dequeue();
                SKBitmap? screenshot = null;

                try
                {
                    screenshot = await monitor.Screenshot;
                }
                catch (Exception ex)
                {
                    // Keep selection on the monitors that opened, for example when a monitor disconnects.
                    DebugHelper.WriteException(ex);
                }

                if (screenshot != null)
                {
                    Show(new AvaloniaRegionCaptureRequest
                    {
                        Screenshot = screenshot,
                        ScreenshotIsOpaque = request.ScreenshotIsOpaque,
                        ScreenBounds = monitor.Bounds,
                        RegionCaptureOptions = request.RegionCaptureOptions,
                        ImageEditorOptions = request.ImageEditorOptions,
                        EnableAnnotations = request.EnableAnnotations,
                        AllowMultipleRegions = request.AllowMultipleRegions,
                        CaptureMonitor = request.CaptureMonitor
                    });
                }
            }

            Task<AvaloniaRegionCaptureResult?> first = await Task.WhenAny(captures);
            return await first;
        }
        finally
        {
            foreach ((_, Task<SKBitmap?> screenshot) in otherMonitors)
            {
                _ = screenshot.ContinueWith(task => task.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
            }

            windows.ForEach(window => window.CancelCapture());
            Dispatcher.UIThread.Post(WarmUp, DispatcherPriority.ApplicationIdle);
        }
    }

    // The second animation frame starts after the first frame of the window drew.
    private static void LogFirstDraw(RegionCaptureWindow window, long startTimestamp)
    {
        window.RequestAnimationFrame(_ =>
        {
            if (window.IsVisible)
            {
                window.RequestAnimationFrame(_ => DebugHelper.WriteLine(
                    $"Region capture shown in {Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds:F0} ms."));
            }
        });
    }

    private static Task WhenDrawnAsync(RegionCaptureWindow window)
    {
        TaskCompletionSource drawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(_ => drawn.TrySetResult());
        return drawn.Task;
    }

    private static async Task LoadSnapTargetsAsync(bool detectControls, IReadOnlySet<long> ignoredHandles, Action<IReadOnlyList<SnapTarget>> loaded)
    {
        if (!PlatformServices.IsInitialized)
        {
            return;
        }

        try
        {
            IWindowService windowService = PlatformServices.Current.Windows;

            if (!windowService.Support.IsSupported)
            {
                return;
            }

            bool includeControls = detectControls &&
                PlatformServices.Current.WindowManagement.GetSupport(WindowManagementFeature.ChildControls).IsSupported;

            loaded(await Task.Run(() =>
            {
                // Enumerating child controls of a hung application can stall; give up after five seconds.
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                return windowService.GetSnapTargets(includeControls, ignoredHandles, timeout.Token);
            }));
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private static void DisposeRequest(AvaloniaRegionCaptureRequest request)
    {
        request.Screenshot.Dispose();
        request.CursorBitmap?.Dispose();
    }

    /// <summary>
    /// Lets the user draw a rectangle over the live desktop and returns it in screen pixels, or null when cancelled.
    /// The selection window is closed when the task completes, so the caller can capture the screen right after.
    /// </summary>
    public static Task<Rectangle?> SelectTransparentRegionAsync(Rectangle screenBounds)
    {
        AvaloniaBootstrapper.EnsureInitialized();

        TaskCompletionSource<Rectangle?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                RegionCaptureTransparentWindow window = new(screenBounds);
                Rectangle? selection = await window.SelectAsync();

                if (selection is Rectangle rectangle)
                {
                    SetLastRegion(rectangle, [rectangle]);
                }

                completion.TrySetResult(selection);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        return completion.Task;
    }
}
