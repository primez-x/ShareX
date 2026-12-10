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
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ShareX.AvaloniaUI.Controls;
using ShareX.AvaloniaUI.Theming;
using ShareX.HelpersLib;
using ShareX.Icons;
using ShareX.Localization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;
using DrawingBitmap = SkiaSharp.SKBitmap;
using DrawingPoint = System.Drawing.Point;
using DrawingSize = System.Drawing.Size;

namespace ShareX;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    // Card margin (4 + 4), padding (6 + 6) and border (1 + 1).
    private const double CardChrome = 22;
    // Dropped while maximized so the caption buttons reach the screen edge.
    private const double WindowFrameThickness = 1;
    private const int PreviewWidth = 600;
    private const int PreviewHeight = 440;

    private readonly ITrayIconService _trayIconService;
    private readonly MainMenuPresenter _menuPresenter;
    private readonly MainMenuBuilder _menuBuilder = new();
    private readonly CaptureLibrary _library = new();
    private readonly UploadInfoManager _actions = new();
    private readonly DispatcherTimer _searchTimer;
    private readonly DispatcherTimer _relativeTimeTimer;
    private CaptureLibraryFilter _filter = CaptureLibraryFilter.All;
    private DrawingSize _thumbnailSize;
    private ScrollViewer? _scrollViewer;
    private CaptureLibraryItem? _selected;
    private CaptureLibraryItem? _hoverItem;
    private int _previewVersion;
    private CancellationTokenSource? _previewCancellation;
    private AvaloniaBitmap? _previewBitmap;
    private PointerPressedEventArgs? _dragTrigger;
    private CaptureLibraryItem? _dragItem;
    private Point _dragStart;
    private bool _dragStarted;
    private bool _libraryStarted;
    private bool _allowClose;
    private bool _disposed;

    public AvaloniaBitmap? TitleBarIcon { get; private set; }
    public bool IsWindowMaximized => WindowState == Avalonia.Controls.WindowState.Maximized;
    public bool IsDarkTheme => ThemeManager.IsDarkTheme;
    public string ThemeToggleText => IsDarkTheme
        ? Strings.ApplicationSettingsWindow_Dark
        : Strings.ApplicationSettingsWindow_Light;
    public string NewCaptureTip => ActionsToolbarWindowIntegration.GetActionTip(HotkeyType.RectangleRegion);

    public MainWindow() : this(MainWindowIntegration.TrayIconService, MainWindowIntegration.MenuPresenter)
    {
    }

    internal MainWindow(ITrayIconService trayIconService, MainMenuPresenter menuPresenter)
    {
        _trayIconService = trayIconService;
        _menuPresenter = menuPresenter;

        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        Title = ApplicationInfo.Title;
        UpdateTitleBarIcon();
        DataContext = this;
        RestoreWindowBounds();
        _library.Gallery.Loader.RenderScaling = RenderScaling;
        ScalingChanged += OnScalingChanged;

        CaptureRows.ItemsSource = _library.Gallery.Rows;
        CaptureRows.AddHandler(PointerPressedEvent, OnRowsPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        CaptureRows.AddHandler(PointerMovedEvent, OnRowsPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        CaptureRows.AddHandler(PointerReleasedEvent, OnRowsPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        CaptureRows.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);
        CaptureRows.AddHandler(GotFocusEvent, OnRowsGotFocus);
        CaptureRows.AddHandler(ContextRequestedEvent, OnRowsContextRequested);
        _library.ItemsChanged += OnLibraryItemsChanged;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ReloadLibrary();
        };

        _relativeTimeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _relativeTimeTimer.Tick += (_, _) =>
        {
            foreach (CaptureLibraryItem item in _library.Items) item.RefreshTime();
        };

        ThemeManager.ThemeChanged += OnThemeChanged;
        Opened += OnOpened;
        Closing += OnClosing;
        PositionChanged += (_, _) => SaveWindowBounds();
        Resized += (_, _) => SaveWindowBounds();
        KeyDown += OnWindowKeyDown;
        UpdatePreview();

        DispatcherTimer.RunOnce(() => Dispatcher.UIThread.Post(WarmUpRegionCapture, DispatcherPriority.ApplicationIdle),
            TimeSpan.FromSeconds(2));
    }

    public void ShowAndActivate()
    {
        if (_menuPresenter.IsTrayMenuOpen)
        {
            _menuPresenter.CloseAllMenus();
            Dispatcher.UIThread.Post(ShowAndActivate);
            return;
        }

        if (!IsVisible)
        {
            // Sleep or a display change can leave the hidden window where no monitor is anymore.
            if (!IsOnScreen(Position))
            {
                CenterOnActiveScreen();
            }

            Show();
        }

        if (WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            WindowState = Avalonia.Controls.WindowState.Normal;
        }

        Activate();
        MainWindowIntegration.ReportVisibility(true);
    }

    public void HideToTray()
    {
        SaveWindowBounds();
        Hide();
        MainWindowIntegration.ReportVisibility(false);
    }

    public void SetTitle(string title)
    {
        Title = title;
    }

    // Run one screen capture and build a spare region selection window while the app is idle,
    // so the first region capture opens as fast as later ones.
    private void WarmUpRegionCapture()
    {
        if (_disposed)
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

    // Thumbnail sizes are layout units, so a scaling change decodes the visible thumbnails again at the new pixel density.
    private void OnScalingChanged(object? sender, EventArgs e)
    {
        _library.Gallery.Loader.RenderScaling = RenderScaling;

        foreach (CaptureLibraryItem item in _library.Items)
        {
            item.ReloadThumbnail();
        }

        UpdatePreview();
    }

    /// <summary>
    /// Runs after menu commands and setting changes. Updates the toolbar, the empty state and the preview actions.
    /// The library data updates through history and task events, so the library loads again only when the thumbnail size changed.
    /// </summary>
    public void RefreshMenus()
    {
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        OnPropertyChanged(nameof(NewCaptureTip));
        UpdateEmptyState();
        UpdatePreviewActions();

        if (_libraryStarted && GetThumbnailSize() != _thumbnailSize)
        {
            ReloadLibrary();
        }
    }

    public void CloseFromHost()
    {
        if (_disposed)
        {
            return;
        }

        _allowClose = true;
        Close();
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _scrollViewer = CaptureRows.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (_scrollViewer != null)
            {
                _scrollViewer.ScrollChanged += OnScrollChanged;
            }
            UpdateColumns();
        }, DispatcherPriority.Loaded);

        _libraryStarted = true;
        _relativeTimeTimer.Start();
        ReloadLibrary();
    }

    #region Title bar

    private void OnThemeToggleClick(object? sender, RoutedEventArgs e)
    {
        string theme = ThemeManager.IsDarkTheme ? "Light" : "Dark";
        ApplicationThemeOptions options = ApplicationState.Settings.ThemeOptions;
        options.Theme = theme;
        options.UseSystemTheme = false;
        SettingManager.SaveApplicationConfigAsync();
    }

    private void OnTopmostClick(object? sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        TaskHelpers.PlayNotificationSoundAsync(NotificationSound.ActionCompleted);
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = Avalonia.Controls.WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e)
    {
        WindowState = IsWindowMaximized
            ? Avalonia.Controls.WindowState.Normal
            : Avalonia.Controls.WindowState.Maximized;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    #endregion Title bar

    #region Toolbar

    private void OnNewCaptureClick(object? sender, RoutedEventArgs e) => RunCaptureAction(HotkeyType.RectangleRegion);

    private static void RunCaptureAction(HotkeyType action) => _ = TaskHelpers.ExecuteJob(action, autoHideMainWindow: true);

    private void OnNewCaptureMenuClick(object? sender, RoutedEventArgs e)
    {
        List<MainMenuEntry> entries = [];

        foreach (HotkeyType action in ApplicationState.Settings.CapturePanelActions ?? [])
        {
            if (action == HotkeyType.None)
            {
                if (entries.Count > 0 && !entries[^1].IsSeparator) entries.Add(MainMenuEntry.Separator());
                continue;
            }

            HotkeyType selectedAction = action;
            entries.Add(new MainMenuEntry(ActionsToolbarWindowIntegration.GetActionLabel(selectedAction),
                TaskHelpers.FindMenuIcon(selectedAction), () => RunCaptureAction(selectedAction)));
        }

        if (entries.Count > 0 && !entries[^1].IsSeparator) entries.Add(MainMenuEntry.Separator());
        entries.Add(new MainMenuEntry(Strings.MainWindow_ShowCapturePanel, AppIcons.Toolbar, ActionsToolbarWindowIntegration.Show));

        _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(entries), NewCaptureMenuButton,
            PlacementMode.BottomEdgeAlignedLeft);
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_libraryStarted) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void OnFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: CaptureLibraryFilter filter })
        {
            return;
        }

        foreach (ToggleButton chip in FilterPanel.Children.OfType<ToggleButton>())
        {
            chip.IsChecked = Equals(chip.Tag, filter);
        }

        if (_filter != filter)
        {
            _filter = filter;
            ReloadLibrary();
        }
    }

    private void OnMoreClick(object? sender, RoutedEventArgs e)
    {
        _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(_menuBuilder.BuildMoreMenu()), MoreButton,
            PlacementMode.BottomEdgeAlignedRight);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => SettingsIntegration.Show();

    #endregion Toolbar

    #region Library

    private static DrawingSize GetThumbnailSize()
    {
        DrawingSize size = ApplicationState.Settings.ThumbnailSize;
        return new DrawingSize(Math.Max(96, size.Width), Math.Max(72, size.Height));
    }

    internal void ReloadLibrary()
    {
        if (_disposed || !_libraryStarted) return;

        Select(null);
        _thumbnailSize = GetThumbnailSize();
        UpdateColumns();
        if (_scrollViewer != null) _scrollViewer.Offset = default;
        _ = _library.ReloadAsync(SearchTextBox.Text ?? string.Empty, _filter, _thumbnailSize.Width, _thumbnailSize.Height);
    }

    internal void RefreshCaptureFile(string filePath)
    {
        foreach (CaptureLibraryItem item in _library.Items)
        {
            if (string.Equals(item.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) item.ReloadThumbnail();
        }

        if (string.Equals(_selected?.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) UpdatePreview();
    }

    private void OnLibraryItemsChanged()
    {
        if (_selected != null && _library.Gallery.IndexOf(_selected) < 0)
        {
            Select(null);
        }
        else if (_selected?.IsTask == true)
        {
            UpdatePreviewText(_selected);
            UpdatePreviewActions();
        }

        UpdateEmptyState();
        Dispatcher.UIThread.Post(LoadMoreIfViewportNotFilled, DispatcherPriority.Background);
    }

    private void UpdateEmptyState()
    {
        bool empty = _library.IsLoaded && _library.Items.Count == 0;
        EmptyState.IsVisible = empty;
        if (!empty) return;

        bool filtered = _library.HasSearchOrFilter;
        EmptyStateTitle.Text = filtered ? Strings.MainWindow_NoMatchingCaptures : Strings.MainWindow_NoCapturesYet;
        EmptyStateHint.IsVisible = !filtered;
        EmptyStateCaptureButton.IsVisible = !filtered;

        string? hotkey = ActionsToolbarWindowIntegration.GetHotkeyText(HotkeyType.RectangleRegion);
        EmptyStateHint.Text = hotkey == null
            ? Strings.MainWindow_CaptureHint
            : string.Format(Strings.MainWindow_CaptureHintHotkey, hotkey);
    }

    private void OnCaptureRowsSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateColumns();

    private void UpdateColumns()
    {
        // The list padding (6 + 6) and the vertical scroll bar take part of the width.
        double availableWidth = CaptureRows.Bounds.Width - 12 - 14;
        double cardWidth = GetThumbnailSize().Width + CardChrome;
        _library.Gallery.UpdateColumns(availableWidth, cardWidth);

        // Center the columns, so the space left over after the last column does not collect on the right side.
        double leftover = Math.Max(0, availableWidth - _library.Gallery.Columns * cardWidth);
        CaptureRows.Padding = new Thickness(6 + Math.Floor(leftover / 2), 6, 6, 6);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scrollViewer == null) return;
        double remaining = _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height - _scrollViewer.Offset.Y;
        if (remaining <= Math.Max(300, _thumbnailSize.Height * 2)) _ = _library.LoadMoreAsync();
    }

    private void LoadMoreIfViewportNotFilled()
    {
        if (_scrollViewer == null || !_library.HasMore) return;
        if (_scrollViewer.Extent.Height <= _scrollViewer.Viewport.Height + 1) _ = _library.LoadMoreAsync();
    }

    private async void OnCardAttached(object? sender, VisualTreeAttachmentEventArgs e) =>
        await _library.Gallery.AttachAsync(sender as Control);

    private void OnCardDetached(object? sender, VisualTreeAttachmentEventArgs e) => _library.Gallery.Detach(sender as Control);

    private async void OnCardDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is Control control && control.IsAttachedToVisualTree())
        {
            _library.Gallery.Detach(control);
            await _library.Gallery.AttachAsync(control);
        }
    }

    private void OnCardPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: CaptureLibraryItem item })
        {
            _hoverItem?.StopHoverAnimation();
            _hoverItem = item;
            item.StartHoverAnimation();
        }
    }

    private void OnCardPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: CaptureLibraryItem item })
        {
            item.StopHoverAnimation();
            if (ReferenceEquals(_hoverItem, item)) _hoverItem = null;
        }
    }

    private void OnCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CaptureLibraryItem item })
        {
            Select(item);
        }
    }

    private static CaptureLibraryItem? GetItem(object? source) =>
        (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true)?.DataContext as CaptureLibraryItem;

    private void OnRowsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) != null)
        {
            return;
        }

        CaptureLibraryItem? item = GetItem(e.Source);
        PointerPoint point = e.GetCurrentPoint(CaptureRows);

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            _menuPresenter.CloseActiveContextMenu();
            if (item != null) Select(item);
            return;
        }

        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        ResetDrag();
        Select(item);

        if (item == null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            Dispatcher.UIThread.Post(() => RunDefaultAction(item));
            return;
        }

        _dragTrigger = e;
        _dragItem = item;
        _dragStart = point.Position;
    }

    private async void OnRowsPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTrigger == null || _dragItem == null || _dragStarted ||
            !e.GetCurrentPoint(CaptureRows).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Point position = e.GetPosition(CaptureRows);
        Size dragSize = Application.Current?.PlatformSettings?.GetTapSize(PointerType.Mouse) ?? new Size(4, 4);
        if (Math.Abs(position.X - _dragStart.X) < dragSize.Width / 2d &&
            Math.Abs(position.Y - _dragStart.Y) < dragSize.Height / 2d)
        {
            return;
        }

        if (!TryGetExistingFile(_dragItem, out string filePath))
        {
            ResetDrag();
            return;
        }

        _dragStarted = true;
        PointerPressedEventArgs trigger = _dragTrigger;
        e.Pointer.Capture(null);

        try
        {
            IStorageFile? file = await StorageProvider.TryGetFileFromPathAsync(filePath);
            if (file != null)
            {
                DataTransfer data = new();
                data.Add(DataTransferItem.CreateFile(file));
                await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Copy);
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
        finally
        {
            ResetDrag();
        }
    }

    private void OnRowsPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        PointerUpdateKind kind = e.GetCurrentPoint(CaptureRows).Properties.PointerUpdateKind;

        if (kind == PointerUpdateKind.LeftButtonReleased && !_dragStarted)
        {
            ResetDrag();
        }
        else if (kind == PointerUpdateKind.RightButtonReleased && GetItem(e.Source) is { } item &&
            (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is Button card)
        {
            _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(BuildItemMenu(item)), card, PlacementMode.Pointer);
            e.Handled = true;
        }
    }

    private void ResetDrag()
    {
        _dragTrigger = null;
        _dragItem = null;
        _dragStarted = false;
    }

    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        CaptureLibraryItem? item = _selected;
        int count = _library.Items.Count;

        if (count > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            int current = item == null ? -1 : _library.Gallery.IndexOf(item);
            int columns = _library.Gallery.Columns;
            int next = e.Key switch
            {
                Key.Left => current - 1,
                Key.Right => current + 1,
                Key.Up => current - columns,
                Key.Down => current + columns,
                Key.Home => 0,
                _ => count - 1
            };
            SelectAndFocus(_library.Items[Math.Clamp(current < 0 ? 0 : next, 0, count - 1)]);
        }
        else if (item == null || !RunShortcut(item, e.Key, e.KeyModifiers)) return;

        e.Handled = true;
    }

    private bool RunShortcut(CaptureLibraryItem item, Key key, KeyModifiers modifiers)
    {
        switch (key, modifiers)
        {
            case (Key.Enter, KeyModifiers.None): RunDefaultAction(item); break;
            case (Key.Enter, KeyModifiers.Control): Actions(item).OpenFile(); break;
            case (Key.Enter, KeyModifiers.Shift): Actions(item).OpenFolder(); break;
            case (Key.C, KeyModifiers.Control): Actions(item).CopyImageOrFile(); break;
            case (Key.C, KeyModifiers.Control | KeyModifiers.Shift): Actions(item).CopyFilePath(); break;
            case (Key.C, KeyModifiers.Shift): Actions(item).CopyFile(); break;
            case (Key.C, KeyModifiers.Alt): Actions(item).CopyImage(); break;
            case (Key.E, KeyModifiers.Control): Actions(item).EditImage(); break;
            case (Key.U, KeyModifiers.Control): ShareItem(item); break;
            case (Key.D, KeyModifiers.Control): Actions(item).Download(); break;
            case (Key.P, KeyModifiers.Control): Actions(item).PinToScreen(); break;
            case (Key.Delete, KeyModifiers.None or KeyModifiers.Shift): DeleteItem(item); break;
            default: return false;
        }

        return true;
    }

    // Tab moves focus onto a card, so the focused card becomes the selected capture and screen readers announce the file name.
    private void OnRowsGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (GetItem(e.Source) is { } item && !ReferenceEquals(_selected, item))
        {
            Select(item);
        }
    }

    // The menu key and Shift+F10 open the menu of the focused card.
    private void OnRowsContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (GetItem(e.Source) is { } item && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is Button card &&
            !e.TryGetPosition(card, out _))
        {
            Select(item);
            _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(BuildItemMenu(item)), card, PlacementMode.BottomEdgeAlignedLeft);
            e.Handled = true;
        }
    }

    private void SelectAndFocus(CaptureLibraryItem item)
    {
        Select(item);
        int index = _library.Gallery.IndexOf(item);
        CaptureRows.ScrollIntoView(index / _library.Gallery.Columns);

        Dispatcher.UIThread.Post(() =>
        {
            CaptureRows.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(x => ReferenceEquals(x.DataContext, item))?
                .Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    private void Select(CaptureLibraryItem? item)
    {
        if (ReferenceEquals(_selected, item)) return;

        if (_selected != null) _selected.IsSelected = false;
        _selected = item;
        if (item != null) item.IsSelected = true;
        UpdatePreview();
    }

    #endregion Library

    #region Preview and actions

    private void UpdatePreview()
    {
        CaptureLibraryItem? item = _selected;
        _previewCancellation?.Cancel();
        _previewCancellation = null;
        SetPreviewBitmap(null);

        PreviewHint.IsVisible = item == null;
        PreviewPanel.IsVisible = item != null;
        if (item == null) return;

        PreviewPlaceholder.Icon = item.PlaceholderIcon;
        PreviewDimensionsLabel.IsVisible = false;
        PreviewDimensions.IsVisible = false;
        UpdatePreviewText(item);
        UpdatePreviewActions();

        int version = ++_previewVersion;

        if (TryGetExistingFile(item, out string filePath))
        {
            CancellationTokenSource cancellation = new();
            _previewCancellation = cancellation;
            _ = LoadPreviewAsync(item, filePath, version, cancellation.Token);
        }
    }

    private void UpdatePreviewText(CaptureLibraryItem item)
    {
        string? filePath = item.FilePath;
        bool fileExists = TryGetExistingFile(item, out _);

        PreviewName.Text = item.FileName;
        PreviewStatus.Text = item.Subtitle;
        PreviewStatus.IsVisible = item.IsTask;
        PreviewDate.Text = item.DateTime == DateTime.MinValue ? string.Empty : item.DateTime.ToString("G");
        PreviewFolder.Text = string.IsNullOrEmpty(filePath) ? string.Empty : Path.GetDirectoryName(filePath);
        PreviewSize.Text = fileExists ? FileHelpers.GetFileSizeReadable(filePath!, ApplicationState.Settings.BinaryUnits) : string.Empty;
        PreviewSizeLabel.IsVisible = PreviewSize.IsVisible = !string.IsNullOrEmpty(PreviewSize.Text);
    }

    private static bool HasErrors(CaptureLibraryItem? item) =>
        item?.Task?.Status == TaskStatus.Failed && item.Task.Info?.Result?.IsError == true;

    private void OnShowErrorsClick(object? sender, RoutedEventArgs e) => _selected?.Task?.ShowErrorWindow();

    private void UpdatePreviewActions()
    {
        CaptureLibraryItem? item = _selected;
        bool fileExists = item != null && TryGetExistingFile(item, out _);
        bool isWorking = item?.Task?.IsWorking == true;

        // A failed upload shows the way to the error details first, so the abnormal state is obvious.
        ShowErrorsButton.IsVisible = HasErrors(item);
        EditButton.IsVisible = fileExists && item!.IsImage && !isWorking;
        OpenButton.IsEnabled = fileExists;
        CopyButton.IsEnabled = fileExists;
        CopyFilePathButton.IsEnabled = !string.IsNullOrEmpty(item?.FilePath);
        ShowInFolderButton.IsEnabled = fileExists;
        ShareButton.IsVisible = fileExists && !isWorking && CanShare(item!.FilePath!);
        DeleteButton.IsEnabled = fileExists && !isWorking;
    }

    private async Task LoadPreviewAsync(CaptureLibraryItem item, string filePath, int version, CancellationToken token)
    {
        try
        {
            // Animated images play frame by frame until another capture is selected.
            if (AnimatedImagePreview.CanBeAnimated(filePath) && await AnimatedImagePreview.PlayAsync(filePath, Math.Max(PreviewWidth, PreviewHeight),
                () => version == _previewVersion && !_disposed,
                SetPreviewBitmap,
                () => !IsVisible || WindowState == Avalonia.Controls.WindowState.Minimized))
            {
                return;
            }

            AvaloniaBitmap? bitmap = await _library.Gallery.Loader.LoadAsync(filePath, PreviewWidth, PreviewHeight, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_selected, item))
            {
                bitmap?.Dispose();
                return;
            }

            SetPreviewBitmap(bitmap);

            if (item.IsImage)
            {
                DrawingSize size = await Task.Run(() => SkiaImageHelpers.GetImageFileDimensions(filePath), token);
                if (!token.IsCancellationRequested && !size.IsEmpty)
                {
                    PreviewDimensions.Text = $"{size.Width} × {size.Height}";
                    PreviewDimensionsLabel.IsVisible = PreviewDimensions.IsVisible = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // A new selection cancels the preview of the previous selection.
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e);
        }
    }

    private void SetPreviewBitmap(AvaloniaBitmap? bitmap)
    {
        AvaloniaBitmap? previous = _previewBitmap;
        _previewBitmap = bitmap;
        PreviewImage.Source = bitmap;
        PreviewPlaceholder.IsVisible = bitmap == null;
        previous?.Dispose();
    }

    // A click on the preview opens the image viewer, which steps through the images of the library.
    private void OnPreviewImagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selected is not { IsImage: true } item || PreviewImage.Source == null || !TryGetExistingFile(item, out string filePath) ||
            !e.GetCurrentPoint(PreviewImage).Properties.IsLeftButtonPressed)
        {
            return;
        }

        string[] images = _library.Items.Select(x => x.FilePath)
            .Where(x => !string.IsNullOrEmpty(x) && FileHelpers.IsImageFile(x) && File.Exists(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>().ToArray();
        ImageViewerWindowIntegration.ShowImage(images, Math.Max(0, Array.IndexOf(images, filePath)), this);
        e.Handled = true;
    }

    private static bool TryGetExistingFile(CaptureLibraryItem item, out string filePath)
    {
        filePath = item.FilePath ?? string.Empty;
        return filePath.Length > 0 && File.Exists(filePath);
    }

    private static bool CanShare(string filePath)
    {
        TaskSettings taskSettings = ApplicationState.DefaultTaskSettings;
        return TaskHelpers.IsShareAvailable(taskSettings.GetFileDestinationByDataType(TaskHelpers.FindDataType(filePath, taskSettings)));
    }

    private IReadOnlyList<MainMenuEntry> BuildItemMenu(CaptureLibraryItem item)
    {
        UploadInfoStatus status = new(item.GetInfo());
        string filePath = status.Info.FilePath ?? string.Empty;
        WorkerTask? task = item.Task;
        bool isWorking = task?.IsWorking == true;
        bool isImage = status.IsImageFile && !isWorking;
        bool hasUrl = status.IsURLExist || status.IsShortenedURLExist || status.IsThumbnailURLExist || status.IsDeletionURLExist;

        return
        [
            new(Strings.MainWindow_Edit, AppIcons.Edit, () => Actions(item).EditImage(), isVisible: isImage,
                inputGesture: new KeyGesture(Key.E, KeyModifiers.Control)),
            new(Strings.MainWindow_EditImageInPhotoEditor, AppIcons.Layers, () => Actions(item).EditImageInPhotoEditor(), isVisible: isImage),
            new(Strings.MainWindow_EditImageInPixelEditor, AppIcons.PixelEditor, () => Actions(item).EditImageInPixelEditor(), isVisible: isImage),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Open, AppIcons.ExternalLink, () => Actions(item).OpenFile(), isVisible: status.IsFileExist,
                inputGesture: new KeyGesture(Key.Enter, KeyModifiers.Control)),
            new(Strings.MainWindow_ShowInFolder, AppIcons.FolderOpen, () => Actions(item).OpenFolder(), isVisible: status.IsFileExist,
                inputGesture: new KeyGesture(Key.Enter, KeyModifiers.Shift)),
            new(Strings.MainWindow_OpenLink, AppIcons.Link, createChildren: () => BuildOpenLinkMenu(item, status), isVisible: hasUrl),
            new(Strings.MainWindow_Copy, AppIcons.Copy, () => Actions(item).CopyImageOrFile(), isVisible: status.IsFileExist,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Control)),
            new(Strings.MainWindow_CopyFilePath, AppIcons.FilePath, () => Actions(item).CopyFilePath(), isVisible: status.IsFilePathValid,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift)),
            new(Strings.MainWindow_CopyAs, AppIcons.Copy, createChildren: () => BuildCopyAsMenu(item, status),
                isVisible: status.IsFilePathValid || hasUrl),
            new(Strings.MainWindow_Share, AppIcons.Share, () => ShareItem(item), isVisible: status.IsFileExist && !isWorking && CanShare(filePath),
                inputGesture: new KeyGesture(Key.U, KeyModifiers.Control)),
            new(Strings.MainWindow_DownloadSelectedUrl, AppIcons.Download, () => Actions(item).Download(), isVisible: status.IsFileURL,
                inputGesture: new KeyGesture(Key.D, KeyModifiers.Control)),
            new(Strings.MainWindow_ShowQRCode, AppIcons.QrCode, () => Actions(item).ShowQRCode(), isVisible: status.IsURLExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_ResizeImage, AppIcons.Resize, () => Actions(item).ResizeImages(), isVisible: isImage),
            new(Strings.MainWindow_TrimVideo, AppIcons.Scissors, () => Actions(item).TrimVideo(), isVisible: status.IsVideoFile && !isWorking),
            new(Strings.MainWindow_TrimAnimatedGif, AppIcons.Scissors, () => Actions(item).TrimAnimatedGif(),
                isVisible: status.IsFileExist && !isWorking && string.Equals(Path.GetExtension(filePath), ".gif", StringComparison.OrdinalIgnoreCase)),
            new(Strings.MainWindow_BeautifyImage, AppIcons.ImageBeautifier, () => Actions(item).BeautifyImage(), isVisible: isImage),
            new(Strings.MainWindow_AddImageEffects, AppIcons.MagicWand, () => Actions(item).AddImageEffects(), isVisible: isImage),
            new(Strings.MainWindow_PinToScreen, AppIcons.Pin, () => Actions(item).PinToScreen(), isVisible: isImage,
                inputGesture: new KeyGesture(Key.P, KeyModifiers.Control)),
            new(Strings.MainWindow_OCRImage, AppIcons.TextRecognition, () => Actions(item).OCRImage(), isVisible: isImage),
            new(Strings.MainWindow_AnalyzeImage, AppIcons.Robot, () => Actions(item).AnalyzeImage(), isVisible: isImage),
            new(Strings.MainWindow_RunAction, AppIcons.Play, createChildren: () => BuildExternalActionsMenu(filePath),
                isVisible: status.IsFileExist && !isWorking && HasExternalActions(filePath)),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_StopUpload, AppIcons.CircleStop, () => task?.Stop(), isVisible: isWorking),
            new(Strings.MainWindow_ShowErrors, AppIcons.Warning, () => task?.ShowErrorWindow(), isVisible: HasErrors(item)),
            new(Strings.MainWindow_ShowResponse, AppIcons.FileText, () => Actions(item).ShowResponse(),
                isVisible: task != null && !isWorking && !string.IsNullOrEmpty(task.Info?.Result?.Response)),
            new(Strings.MainWindow_RemoveFromList, AppIcons.ClearList, () => RemoveTask(task!), isVisible: task != null && !isWorking),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Delete, AppIcons.Trash, () => DeleteItem(item), isVisible: status.IsFileExist && !isWorking,
                inputGesture: new KeyGesture(Key.Delete))
        ];
    }

    private IReadOnlyList<MainMenuEntry> BuildOpenLinkMenu(CaptureLibraryItem item, UploadInfoStatus status) =>
    [
        new(Strings.MainWindow_Url, AppIcons.Link, () => Actions(item).OpenURL(), isVisible: status.IsURLExist),
        new(Strings.MainWindow_ShortenedUrl, AppIcons.ShortLink, () => Actions(item).OpenShortenedURL(), isVisible: status.IsShortenedURLExist),
        new(Strings.MainWindow_ThumbnailUrl, AppIcons.Image, () => Actions(item).OpenThumbnailURL(), isVisible: status.IsThumbnailURLExist),
        new(Strings.MainWindow_DeletionUrl, AppIcons.Trash, () => Actions(item).OpenDeletionURL(), isVisible: status.IsDeletionURLExist)
    ];

    private IReadOnlyList<MainMenuEntry> BuildCopyAsMenu(CaptureLibraryItem item, UploadInfoStatus status)
    {
        List<MainMenuEntry> entries =
        [
            new(Strings.MainWindow_File, AppIcons.File, () => Actions(item).CopyFile(), isVisible: status.IsFileExist,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Shift)),
            new(Strings.MainWindow_Image, AppIcons.Image, () => Actions(item).CopyImage(), isVisible: status.IsImageFile,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Alt)),
            new(Strings.MainWindow_ImageDimensions, AppIcons.Ruler, () => Actions(item).CopyImageDimensions(), isVisible: status.IsImageFile),
            new(Strings.MainWindow_Text, AppIcons.FileText, () => Actions(item).CopyText(), isVisible: status.IsTextFile),
            new(Strings.MainWindow_ThumbnailFile, AppIcons.FileImage, () => Actions(item).CopyThumbnailFile(), isVisible: status.IsThumbnailFileExist),
            new(Strings.MainWindow_ThumbnailImage, AppIcons.Images, () => Actions(item).CopyThumbnailImage(), isVisible: status.IsThumbnailFileExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Url, AppIcons.Link, () => Actions(item).CopyURL(), isVisible: status.IsURLExist),
            new(Strings.MainWindow_ShortenedUrl, AppIcons.ShortLink, () => Actions(item).CopyShortenedURL(), isVisible: status.IsShortenedURLExist),
            new(Strings.MainWindow_ThumbnailUrl, AppIcons.Image, () => Actions(item).CopyThumbnailURL(), isVisible: status.IsThumbnailURLExist),
            new(Strings.MainWindow_DeletionUrl, AppIcons.Trash, () => Actions(item).CopyDeletionURL(), isVisible: status.IsDeletionURLExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_HtmlLink, AppIcons.Code, () => Actions(item).CopyHTMLLink(), isVisible: status.IsURLExist),
            new(Strings.MainWindow_HtmlImage, AppIcons.FileCode, () => Actions(item).CopyHTMLImage(), isVisible: status.IsImageURL),
            new(Strings.MainWindow_HtmlLinkedImage, AppIcons.Braces, () => Actions(item).CopyHTMLLinkedImage(),
                isVisible: status.IsImageURL && status.IsThumbnailURLExist),
            new(Strings.MainWindow_ForumLink, AppIcons.Message, () => Actions(item).CopyForumLink(), isVisible: status.IsURLExist),
            new(Strings.MainWindow_ForumImage, AppIcons.Messages, () => Actions(item).CopyForumImage(), isVisible: status.IsImageURL),
            new(Strings.MainWindow_ForumLinkedImage, AppIcons.MessageShare, () => Actions(item).CopyForumLinkedImage(),
                isVisible: status.IsImageURL && status.IsThumbnailURLExist),
            new(Strings.MainWindow_MarkdownLink, AppIcons.Link, () => Actions(item).CopyMarkdownLink(), isVisible: status.IsURLExist),
            new(Strings.MainWindow_MarkdownImage, AppIcons.Image, () => Actions(item).CopyMarkdownImage(), isVisible: status.IsImageURL),
            new(Strings.MainWindow_MarkdownLinkedImage, AppIcons.Images, () => Actions(item).CopyMarkdownLinkedImage(),
                isVisible: status.IsImageURL && status.IsThumbnailURLExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_FileName, AppIcons.File, () => Actions(item).CopyFileName(), isVisible: status.IsFilePathValid),
            new(Strings.MainWindow_FileNameWithExtension, AppIcons.Files, () => Actions(item).CopyFileNameWithExtension(),
                isVisible: status.IsFilePathValid),
            new(Strings.MainWindow_Folder, AppIcons.Folder, () => Actions(item).CopyFolder(), isVisible: status.IsFilePathValid)
        ];

        if (status.IsURLExist && ApplicationState.Settings.ClipboardContentFormats?.Count > 0)
        {
            entries.Add(MainMenuEntry.Separator());
            foreach (ClipboardFormat format in ApplicationState.Settings.ClipboardContentFormats)
            {
                string pattern = format.Format;
                entries.Add(new(format.Description, AppIcons.ClipboardCopy, () => Actions(item).CopyCustomFormat(pattern)));
            }
        }

        return entries;
    }

    private static bool HasExternalActions(string filePath) =>
        ApplicationState.DefaultTaskSettings.ExternalPrograms.Any(x => !string.IsNullOrEmpty(x.Name) && x.CheckExtension(filePath));

    private static IReadOnlyList<MainMenuEntry> BuildExternalActionsMenu(string filePath) =>
        ApplicationState.DefaultTaskSettings.ExternalPrograms
            .Where(x => !string.IsNullOrEmpty(x.Name) && x.CheckExtension(filePath))
            .Select(action => new MainMenuEntry(action.Name.Truncate(50, "..."), AppIcons.Play, async () => await action.RunAsync(filePath)))
            .ToArray();

    /// <summary>Points the item actions at one capture. The actions read the file and the links of the capture again on each call.</summary>
    private UploadInfoManager Actions(CaptureLibraryItem item)
    {
        _actions.UpdateSelectedItems([item.GetInfo()]);
        return _actions;
    }

    private void RunDefaultAction(CaptureLibraryItem item)
    {
        if (item.IsImage && item.Task?.IsWorking != true) Actions(item).EditImage();
        else Actions(item).OpenFile();
    }

    private void OnEditClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.EditImage());
    private void OnOpenClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.OpenFile());
    private void OnCopyClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.CopyImageOrFile());
    private void OnCopyFilePathClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.CopyFilePath());
    private void OnShowInFolderClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.OpenFolder());
    private void OnShareClick(object? sender, RoutedEventArgs e)
    {
        if (_selected != null) ShareItem(_selected);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_selected != null) DeleteItem(_selected);
    }

    private void WithSelected(Action<UploadInfoManager> action)
    {
        if (_selected != null) action(Actions(_selected));
    }

    private void ShareItem(CaptureLibraryItem item)
    {
        if (CanShare(item.FilePath ?? string.Empty)) Actions(item).Upload();
    }

    private static void RemoveTask(WorkerTask task)
    {
        // A removed task stays removed after a restart, so the tray recent items list forgets the task too.
        TaskManager.RecentManager.Remove(task);
        TaskManager.Remove(task);
    }

    private void DeleteItem(CaptureLibraryItem item)
    {
        if (!TryGetExistingFile(item, out string filePath) || item.Task?.IsWorking == true || !TaskHelpers.ConfirmFileDelete())
        {
            return;
        }

        FileHelpers.DeleteFile(filePath, true);
        TaskManager.RecentManager.RemoveFile(filePath);

        // Only the file is deleted. The history item stays, so upload links and deletion links are kept.
        // The library forgets the file first, so a failed task card does not bring back the history card of the deleted file.
        _library.RemoveFile(filePath);
        if (item.Task != null) TaskManager.Remove(item.Task);
    }

    #endregion Preview and actions

    #region Window

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchTextBox.IsFocused && !string.IsNullOrEmpty(SearchTextBox.Text))
        {
            SearchTextBox.Text = string.Empty;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
        }
        else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
        }
        else if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
        {
            UploadManager.ClipboardUploadMainWindow();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    private void OnDragEnter(object? sender, DragEventArgs e) => UpdateDropOverlay(e);

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e) => UpdateDropOverlay(e);

    private void UpdateDropOverlay(DragEventArgs e)
    {
        // A card dragged out of the library must not upload when the card drops back on the window.
        if (_dragStarted)
        {
            DropOverlay.IsVisible = false;
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        bool hasFiles = e.DataTransfer.TryGetFiles()?.Any() == true;
        bool hasText = !string.IsNullOrEmpty(e.DataTransfer.TryGetText());
        bool supported = hasFiles || hasText;

        e.DragEffects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.IsVisible = supported;

        if (hasFiles)
        {
            DropOverlayTitle.Text = Strings.MainWindow_ReleaseToUploadFiles;
            DropOverlayDescription.Text = Strings.MainWindow_FilesDroppedUploadDescription;
        }
        else if (hasText)
        {
            DropOverlayTitle.Text = Strings.MainWindow_ReleaseToUploadText;
            DropOverlayDescription.Text = Strings.MainWindow_TextDroppedUploadDescription;
        }

        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        e.Handled = true;

        if (_dragStarted)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        UploadManager.DragDropUpload(e.DataTransfer);
    }

    private void OnThemeChanged(object? sender, Avalonia.Styling.ThemeVariant theme) =>
        Dispatcher.UIThread.Post(() =>
        {
            RequestedThemeVariant = theme;
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(ThemeToggleText));
        });

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose && ApplicationState.Settings.ShowTray)
        {
            e.Cancel = true;
            HideToTray();
            SettingManager.SaveAllSettingsAsync();

            if (ApplicationState.Settings.FirstTimeMinimizeToTray)
            {
                TaskHelpers.ShowNotificationTip(Strings.ShareXIsMinimizedToTheSystemTray, "ShareX", 8000);
                ApplicationState.Settings.FirstTimeMinimizeToTray = false;
            }

            return;
        }

        if (!_allowClose)
        {
            e.Cancel = true;
            Dispatcher.UIThread.Post(ApplicationLifecycle.ForceClose);
            return;
        }

        DisposeWindowResources();
    }

    private void DisposeWindowResources()
    {
        if (_disposed)
        {
            return;
        }

        SaveWindowBounds();
        _disposed = true;
        _searchTimer.Stop();
        _relativeTimeTimer.Stop();
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ScalingChanged -= OnScalingChanged;
        if (_scrollViewer != null) _scrollViewer.ScrollChanged -= OnScrollChanged;
        _library.ItemsChanged -= OnLibraryItemsChanged;
        _previewCancellation?.Cancel();
        _previewVersion++;
        SetPreviewBitmap(null);
        _hoverItem = null;
        _library.Dispose();
        ResetDrag();
        _menuPresenter.CloseAllMenus();
        _trayIconService.Visible = false;
        TitleBarIcon?.Dispose();
    }





    private void RestoreWindowBounds()
    {
        DrawingSize savedSize = ApplicationState.Settings.MainFormSize;
        if (ApplicationState.Settings.RememberMainFormSize && !savedSize.IsEmpty)
        {
            Width = Math.Max(MinWidth, savedSize.Width);
            Height = Math.Max(MinHeight, savedSize.Height);
        }

        DrawingPoint savedPosition = ApplicationState.Settings.MainFormPosition;
        if (ApplicationState.Settings.RememberMainFormPosition && !savedPosition.IsEmpty &&
            IsOnScreen(new PixelPoint(savedPosition.X, savedPosition.Y)))
        {
            Position = new PixelPoint(savedPosition.X, savedPosition.Y);
            WindowStartupLocation = WindowStartupLocation.Manual;
        }
    }

    private bool IsOnScreen(PixelPoint position)
    {
        PixelRect bounds = new(position, PixelSize.FromSize(new Size(Width, Height), DesktopScaling));
        return Screens.All.Any(screen => screen.WorkingArea.Intersects(bounds));
    }

    private void CenterOnActiveScreen()
    {
        DrawingPoint cursorPosition = CaptureHelpers.GetCursorPosition();
        Avalonia.Platform.Screen? screen = Screens.ScreenFromPoint(new PixelPoint(cursorPosition.X, cursorPosition.Y)) ?? Screens.Primary;
        if (screen == null)
        {
            return;
        }

        PixelRect workingArea = screen.WorkingArea;
        PixelSize size = PixelSize.FromSize(new Size(Width, Height), screen.Scaling);
        Position = new PixelPoint(workingArea.X + (workingArea.Width - size.Width) / 2, workingArea.Y + (workingArea.Height - size.Height) / 2);
    }

    private void SaveWindowBounds()
    {
        if (_disposed || WindowState != Avalonia.Controls.WindowState.Normal)
        {
            return;
        }

        ApplicationState.Settings.MainFormPosition = new DrawingPoint(Position.X, Position.Y);
        ApplicationState.Settings.MainFormSize = new DrawingSize((int)Math.Round(ClientSize.Width), (int)Math.Round(ClientSize.Height));
    }

    private void UpdateTitleBarIcon()
    {
        using DrawingBitmap bitmap = SkiaImageHelpers.ByteArrayToBitmap(ShareXResources.IconBytes);
        using MemoryStream stream = new();
        bitmap.Save(stream, SkiaSharp.SKEncodedImageFormat.Png);
        stream.Position = 0;

        AvaloniaBitmap? previous = TitleBarIcon;
        TitleBarIcon = new AvaloniaBitmap(stream);
        OnPropertyChanged(nameof(TitleBarIcon));
        previous?.Dispose();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            OnPropertyChanged(nameof(IsWindowMaximized));
            WindowFrame.BorderThickness = new Thickness(IsWindowMaximized ? 0 : WindowFrameThickness);
        }
        else if (change.Property == IconProperty)
        {
            UpdateTitleBarIcon();
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    #endregion Window
}
