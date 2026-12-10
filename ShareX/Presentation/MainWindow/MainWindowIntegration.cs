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

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ShareX.HelpersLib;
using ShareX.Localization;
using ShareX.UploadersLib;
using System;

namespace ShareX;

public static class MainWindowIntegration
{
    private static MainWindow? _window;
    private static ITrayIconService? _trayIconService;
    private static MainMenuPresenter? _menuPresenter;
    private static bool _isVisible;
    private static bool _warmUpScheduled;
    private static bool _isClosed;

    public static bool IsInitialized => _menuPresenter != null;
    public static bool IsVisible => _isVisible;
    internal static IntPtr WindowHandle => _window?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    internal static MainWindow? Instance => _window;
    internal static ITrayIconService TrayIconService => _trayIconService ??
        throw new InvalidOperationException("The main window integration is not initialized.");
    internal static MainMenuPresenter MenuPresenter => _menuPresenter ??
        throw new InvalidOperationException("The main window integration is not initialized.");

    internal static void Initialize(ITrayIconService trayIconService, bool show)
    {
        RunOnUiThread(() =>
        {
            _isClosed = false;

            if (_menuPresenter == null)
            {
                _trayIconService = trayIconService;
                _menuPresenter = new MainMenuPresenter(trayIconService);
            }

            if (!_warmUpScheduled)
            {
                _warmUpScheduled = true;
                DispatcherTimer.RunOnce(() => Dispatcher.UIThread.Post(WarmUpRegionCapture, DispatcherPriority.ApplicationIdle),
                    TimeSpan.FromSeconds(2));
            }

            if (show)
            {
                MainWindow window = EnsureWindow();
                window.ShowAndActivate();
                _isVisible = true;
            }
        });
    }

    private static MainWindow EnsureWindow()
    {
        if (_window != null)
        {
            return _window;
        }

        ITrayIconService trayIconService = TrayIconService;
        MainMenuPresenter menuPresenter = MenuPresenter;
        MainWindow window = new MainWindow(trayIconService, menuPresenter);
        _window = window;

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = window;
        }

        window.Closed += (_, _) =>
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime &&
                ReferenceEquals(lifetime.MainWindow, window))
            {
                lifetime.MainWindow = null;
            }

            _window = null;
            _isVisible = false;

            if (_isClosed && _menuPresenter != null)
            {
                _menuPresenter.Dispose();
                _menuPresenter = null;
            }
        };

        return window;
    }

    private static void WarmUpRegionCapture()
    {
        if (_isClosed)
        {
            return;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();

        try
        {
            CaptureHelpers.GetScreenBounds();
            WindowsImageInterop.Capture(new System.Drawing.Rectangle(0, 0, 1, 1))?.Dispose();
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e, "Screen capture warm-up failed.");
        }

        ScreenCaptureLib.Presentation.RegionCapture.RegionCaptureIntegration.WarmUp();

        DebugHelper.WriteLine($"Region capture warm-up: {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms");
    }

    public static void Activate()
    {
        RunOnUiThread(() =>
        {
            if (_menuPresenter == null || _isClosed)
            {
                return;
            }

            MainWindow window = EnsureWindow();
            window.ShowAndActivate();
            _isVisible = window.IsVisible;
        });
    }

    public static void Hide()
    {
        RunOnUiThread(() =>
        {
            _window?.HideToTray();
            _isVisible = false;
        });
    }

    public static void Close()
    {
        RunOnUiThread(() =>
        {
            _isClosed = true;

            if (_window != null)
            {
                _window.CloseFromHost();
            }
            else if (_menuPresenter != null)
            {
                _menuPresenter.Dispose();
                _menuPresenter = null;
            }

            _isVisible = false;
        });
    }

    public static void SetTitle(string title) => RunOnUiThread(() =>
    {
        _window?.SetTitle(title);
        if (_trayIconService != null) _trayIconService.ToolTipText = title;
    });

    public static void SetTrayVisible(bool visible) => RunOnUiThread(() =>
    {
        if (_trayIconService != null) _trayIconService.Visible = visible;
    });

    public static void SetTrayIcon(byte[] iconBytes) => RunOnUiThread(() => _trayIconService?.SetIcon(iconBytes));

    public static void ShowTrayMenu() => RunOnUiThread(() => _menuPresenter?.ShowTrayMenu());

    public static void RefreshMenus() => RunOnUiThread(() => _window?.RefreshMenus());

    // A backup import or export reconnects History, so the library reads the new database.
    public static void ReloadLibrary() => RunOnUiThread(() => _window?.ReloadLibrary());

    public static void RefreshCaptureFile(string filePath) => RunOnUiThread(() => _window?.RefreshCaptureFile(filePath));

    internal static void SetScreenshotDelay(decimal delay)
    {
        ApplicationState.DefaultTaskSettings.CaptureSettings.ScreenshotDelay = delay;
        RefreshMenus();
    }

    internal static void ExecuteCommand(MainFormCommand command) => RunOnUiThread(() =>
    {
        switch (command)
        {
            case MainFormCommand.Settings:
                SettingsIntegration.Show();
                break;
            case MainFormCommand.TaskSettings:
                TaskSettingsIntegration.Show(ApplicationState.DefaultTaskSettings, true, () =>
                {
                    if (!ApplicationLifecycle.IsClosing)
                    {
                        RefreshMenus();
                        SettingManager.SaveApplicationConfigAsync();
                    }
                });
                break;
            case MainFormCommand.HotkeySettings:
                HotkeySettingsIntegration.Show();
                break;
            case MainFormCommand.ScreenshotsFolder:
                TaskHelpers.OpenScreenshotsFolder();
                break;
            case MainFormCommand.History:
                TaskHelpers.OpenHistory();
                break;
            case MainFormCommand.ImageHistory:
                TaskHelpers.OpenImageHistory();
                break;
            case MainFormCommand.Stats:
                TaskHelpers.OpenStats();
                break;
            case MainFormCommand.DebugLog:
                TaskHelpers.OpenDebugLog();
                break;
            case MainFormCommand.DisplayDiagnostics:
                DisplayDiagnosticsWindowIntegration.Show();
                break;
            case MainFormCommand.TestImageUpload:
                UploadManager.UploadImage(ShareXResources.Logo);
                break;
            case MainFormCommand.TestTextUpload:
                UploadManager.UploadText(Strings.MainForm_tsmiTestTextUpload_Click_Text_upload_test);
                break;
            case MainFormCommand.TestFileUpload:
                UploadManager.UploadImage(ShareXResources.Logo, ImageDestination.FileUploader, ApplicationState.DefaultTaskSettings.FileDestination);
                break;
            case MainFormCommand.Donate:
#if STEAM
                URLHelpers.OpenURL(Links.Website);
#else
                URLHelpers.OpenURL(Links.Donate);
#endif
                break;
            case MainFormCommand.X:
                URLHelpers.OpenURL(Links.XFollow);
                break;
            case MainFormCommand.Discord:
                URLHelpers.OpenURL(Links.Discord);
                break;
            case MainFormCommand.About:
                AboutWindowIntegration.Show();
                break;
        }
    });

    internal static void ReportVisibility(bool visible) => _isVisible = visible;

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
