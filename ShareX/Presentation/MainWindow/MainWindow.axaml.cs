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
using ShareX.Platform;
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
    // The card that the preview pane shows while one card is selected.
    private CaptureLibraryItem? _previewItem;
    // The cards that the selection summary shows while several cards are selected.
    private IReadOnlyList<CaptureLibraryItem>? _summaryItems;
    // The card whose selection a pointer press already set. The click that follows the press does not select again.
    private CaptureLibraryItem? _pointerSelectedItem;
    private CaptureLibraryItem? _hoverItem;
    private CaptureLibraryItem? _combineTarget;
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
    public bool UsesSystemWindowButtons => PlatformServices.IsInitialized && PlatformServices.Current.Windows.UsesSystemWindowButtons;
    public bool ShowCustomCaptionButtons => !UsesSystemWindowButtons;
    public Thickness TitleBarContentMargin => UsesSystemWindowButtons && WindowState != Avalonia.Controls.WindowState.FullScreen
        ? new Thickness(78, 0, 12, 0)
        : new Thickness(14, 0, 12, 0);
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
        if (UsesSystemWindowButtons)
        {
            WindowDecorations = Avalonia.Controls.WindowDecorations.Full;
            WindowFrame.BorderThickness = new Thickness(0);
        }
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
        CaptureRows.AddHandler(CaptureCard.SelectionRequestedEvent, OnCardSelectionRequested);
        _library.ItemsChanged += OnLibraryItemsChanged;
        _library.SelectionChanged += OnLibrarySelectionChanged;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ReloadLibrary();
        };

        _relativeTimeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _relativeTimeTimer.Tick += (_, _) =>
        {
            if (!IsVisible) return;
            DateTime cutoff = DateTime.Today.AddDays(-1);
            foreach (CaptureLibraryItem item in _library.Items)
            {
                if (item.DateTime >= cutoff) item.RefreshTime();
            }
        };

        ThemeManager.ThemeChanged += OnThemeChanged;
        Opened += OnOpened;
        Closing += OnClosing;
        PositionChanged += (_, _) => SaveWindowBounds();
        Resized += (_, _) => SaveWindowBounds();
        KeyDown += OnWindowKeyDown;
        UpdatePreview();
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
        if (_libraryStarted) _relativeTimeTimer.Start();
        MainWindowIntegration.ReportVisibility(true);
    }

    public void HideToTray()
    {
        _relativeTimeTimer.Stop();
        SaveWindowBounds();
        Hide();
        MainWindowIntegration.ReportVisibility(false);
    }

    public void SetTitle(string title)
    {
        Title = title;
    }

    // Thumbnail sizes are layout units, so a scaling change decodes the visible thumbnails again at the new pixel density.
    private void OnScalingChanged(object? sender, EventArgs e)
    {
        _library.Gallery.Loader.RenderScaling = RenderScaling;

        foreach (CaptureLibraryItem item in _library.Items)
        {
            item.ReloadThumbnail();
        }

        UpdatePreview(reload: true);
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
            FeatureSupport support = TaskFeatureSupport.Get(selectedAction);
            entries.Add(new MainMenuEntry(ActionsToolbarWindowIntegration.GetActionLabel(selectedAction),
                TaskHelpers.FindMenuIcon(selectedAction), () => RunCaptureAction(selectedAction),
                isEnabled: support.IsSupported, toolTip: support.Reason));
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

        if (string.Equals(_previewItem?.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) UpdatePreview(reload: true);
    }

    private void OnLibraryItemsChanged()
    {
        UpdatePreview();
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

    // Invoke from UI Automation, Enter or Space selects only the card. A pointer press already set the selection.
    private void OnCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CaptureLibraryItem item } && !ReferenceEquals(_pointerSelectedItem, item))
        {
            Select(item);
        }
    }

    private void OnCardSelectionRequested(object? sender, CaptureCardSelectionEventArgs e)
    {
        if (e.Source is not Control { DataContext: CaptureLibraryItem item }) return;

        switch (e.Kind)
        {
            case CaptureCardSelectionKind.Select: Select(item); break;
            case CaptureCardSelectionKind.Add: _library.AddToSelection(item); break;
            case CaptureCardSelectionKind.Remove: _library.RemoveFromSelection(item); break;
        }

        e.Handled = true;
    }

    private void OnLibrarySelectionChanged() => UpdatePreview();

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
            // A right click on a selected card keeps the selection, so the menu acts on every selected card.
            if (item != null && !item.IsSelected) Select(item);
            return;
        }

        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        ResetDrag();
        _pointerSelectedItem = item;

        bool control = GetShortcutModifiers(e.KeyModifiers).HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (item == null)
        {
            Select(null);
            return;
        }

        if (shift)
        {
            _library.SelectRange(item, additive: control);
            return;
        }

        if (control)
        {
            _library.Toggle(item);
            return;
        }

        Select(item);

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

        // The card raises the click after this handler, so the pointer selection is forgotten after the click.
        Dispatcher.UIThread.Post(() => _pointerSelectedItem = null);

        if (kind == PointerUpdateKind.LeftButtonReleased && !_dragStarted)
        {
            ResetDrag();
        }
        else if (kind == PointerUpdateKind.RightButtonReleased && GetItem(e.Source) is { } item &&
            (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is Button card)
        {
            _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(BuildItemMenu(GetMenuItems(item))), card, PlacementMode.Pointer);
            e.Handled = true;
        }
    }

    // The menu of a selected card acts on every selected card. The menu of another card acts on that card.
    private IReadOnlyList<CaptureLibraryItem> GetMenuItems(CaptureLibraryItem item) =>
        item.IsSelected ? _library.SelectedItems : [item];

    private void ResetDrag()
    {
        _dragTrigger = null;
        _dragItem = null;
        _dragStarted = false;
        SetCombineTarget(null);
    }

    // Shortcuts are written with Ctrl. The platform's command key (Command on macOS) takes the place of Ctrl, as in the menus.
    private static KeyModifiers GetShortcutModifiers(KeyModifiers modifiers)
    {
        KeyModifiers command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (command == KeyModifiers.Control) return modifiers;

        KeyModifiers result = modifiers & ~(command | KeyModifiers.Control);
        if (modifiers.HasFlag(command)) result |= KeyModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= command;
        return result;
    }

    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        IReadOnlyList<CaptureLibraryItem> selected = _library.SelectedItems;
        int count = _library.Items.Count;
        KeyModifiers modifiers = GetShortcutModifiers(e.KeyModifiers);
        bool shift = modifiers == KeyModifiers.Shift;

        if (count > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End &&
            modifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            // Arrow keys move from the card that has the keyboard focus.
            CaptureLibraryItem? current = GetItem(FocusManager?.GetFocusedElement()) ?? _library.CurrentItem;
            int index = current == null ? -1 : _library.Gallery.IndexOf(current);
            int columns = _library.Gallery.Columns;
            int next = e.Key switch
            {
                Key.Left => index - 1,
                Key.Right => index + 1,
                Key.Up => index - columns,
                Key.Down => index + columns,
                Key.Home => 0,
                _ => count - 1
            };
            CaptureLibraryItem target = _library.Items[Math.Clamp(index < 0 ? 0 : next, 0, count - 1)];

            if (shift) _library.SelectRange(target, additive: false);
            else Select(target);

            FocusCard(target);
        }
        else if (count > 0 && e.Key == Key.A && modifiers == KeyModifiers.Control)
        {
            _library.SelectAll();
        }
        else if (selected.Count == 0 || !RunShortcut(selected, e.Key, modifiers)) return;

        e.Handled = true;
    }

    // Shortcuts for one card act on that card. Delete, copy and show in folder also act on several cards.
    private bool RunShortcut(IReadOnlyList<CaptureLibraryItem> items, Key key, KeyModifiers modifiers)
    {
        CaptureLibraryItem item = items[0];
        bool single = items.Count == 1;

        switch (key, modifiers)
        {
            case (Key.Enter, KeyModifiers.None) when single: RunDefaultAction(item); break;
            case (Key.Enter, KeyModifiers.Control) when single: Actions(items).OpenFile(); break;
            case (Key.Enter, KeyModifiers.Shift): Actions(items).OpenFolder(); break;
            case (Key.C, KeyModifiers.Control): Actions(items).CopyImageOrFile(); break;
            case (Key.C, KeyModifiers.Control | KeyModifiers.Shift): Actions(items).CopyFilePath(); break;
            case (Key.C, KeyModifiers.Shift): Actions(items).CopyFile(); break;
            case (Key.C, KeyModifiers.Alt) when single: Actions(items).CopyImage(); break;
            case (Key.E, KeyModifiers.Control) when single: Actions(items).EditImage(); break;
            case (Key.U, KeyModifiers.Control) when single: ShareItem(item); break;
            case (Key.D, KeyModifiers.Control) when single: Actions(items).Download(); break;
            case (Key.P, KeyModifiers.Control) when single: Actions(items).PinToScreen(); break;
            case (Key.Delete, KeyModifiers.None or KeyModifiers.Shift): DeleteItems(items); break;
            default: return false;
        }

        return true;
    }

    // Tab moves focus onto a card, so the focused card becomes the selected capture and screen readers announce the file name.
    // Focus on a card that is already selected keeps the selection, and a pointer press sets the selection itself. UI Automation
    // moves the focus to a card before the card's selection pattern runs, so focus from code must not change the selection.
    private void OnRowsGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod == NavigationMethod.Tab && GetItem(e.Source) is { IsSelected: false } item)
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
            if (!item.IsSelected) Select(item);
            _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(BuildItemMenu(GetMenuItems(item))), card,
                PlacementMode.BottomEdgeAlignedLeft);
            e.Handled = true;
        }
    }

    private void FocusCard(CaptureLibraryItem item)
    {
        int index = _library.Gallery.IndexOf(item);
        CaptureRows.ScrollIntoView(index / _library.Gallery.Columns);

        Dispatcher.UIThread.Post(() =>
        {
            CaptureRows.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(x => ReferenceEquals(x.DataContext, item))?
                .Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    private void Select(CaptureLibraryItem? item) => _library.SelectOnly(item);

    #endregion Library

    #region Preview and actions

    /// <summary>
    /// Shows the preview of one selected card, or the summary of several selected cards. The preview of the same card loads
    /// the image again only when <paramref name="reload"/> is true, for example after the file changed.
    /// </summary>
    private void UpdatePreview(bool reload = false)
    {
        IReadOnlyList<CaptureLibraryItem> selected = _library.SelectedItems;
        CaptureLibraryItem? item = selected.Count == 1 ? selected[0] : null;

        PreviewHint.IsVisible = selected.Count == 0;
        PreviewPanel.IsVisible = selected.Count > 0;

        if (item != null && ReferenceEquals(item, _previewItem) && !reload)
        {
            UpdatePreviewText(item);
            UpdatePreviewActions();
            return;
        }

        // Task progress updates the library often. The summary of the same idle cards does not read the files again.
        if (selected.Count > 1 && _summaryItems != null && !reload && selected.SequenceEqual(_summaryItems) && !selected.Any(x => x.IsTask))
        {
            return;
        }

        _previewItem = item;
        _summaryItems = selected.Count > 1 ? selected : null;
        // A new version stops the animated image of the previous preview.
        int version = ++_previewVersion;
        _previewCancellation?.Cancel();
        _previewCancellation = null;
        SetPreviewBitmap(null);
        PreviewDimensionsLabel.IsVisible = false;
        PreviewDimensions.IsVisible = false;
        UpdatePreviewActions();

        if (selected.Count > 1)
        {
            UpdateSelectionSummary(selected, version);
            return;
        }

        if (item == null) return;

        PreviewPlaceholder.Icon = item.PlaceholderIcon;
        UpdatePreviewText(item);

        if (TryGetExistingFile(item, out string filePath))
        {
            CancellationTokenSource cancellation = new();
            _previewCancellation = cancellation;
            _ = LoadPreviewAsync(item, filePath, version, cancellation.Token);
        }
    }

    private void UpdateSelectionSummary(IReadOnlyList<CaptureLibraryItem> selected, int version)
    {
        PreviewPlaceholder.Icon = AppIcons.Images;
        PreviewName.Text = string.Format(Strings.MainWindow_CapturesSelected, selected.Count);
        PreviewStatus.IsVisible = false;
        PreviewDateLabel.IsVisible = PreviewDate.IsVisible = false;
        PreviewFolderLabel.IsVisible = PreviewFolder.IsVisible = false;
        PreviewSize.Text = string.Empty;
        PreviewSizeLabel.IsVisible = PreviewSize.IsVisible = false;

        string[] paths = selected.Select(x => x.FilePath).Where(x => !string.IsNullOrEmpty(x)).Cast<string>().ToArray();
        bool binaryUnits = ApplicationState.Settings.BinaryUnits;
        CancellationTokenSource cancellation = new();
        _previewCancellation = cancellation;
        CancellationToken token = cancellation.Token;

        _ = Task.Run(() =>
        {
            long totalSize = 0;
            foreach (string path in paths)
            {
                if (token.IsCancellationRequested) return;
                if (File.Exists(path))
                {
                    totalSize += Math.Max(0, FileHelpers.GetFileSize(path));
                }
            }

            if (token.IsCancellationRequested) return;
            string sizeText = totalSize.ToSizeString(binaryUnits);
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || version != _previewVersion || token.IsCancellationRequested) return;
                PreviewSize.Text = sizeText;
                PreviewSizeLabel.IsVisible = PreviewSize.IsVisible = true;
            });
        }, token);
    }

    private void UpdatePreviewText(CaptureLibraryItem item)
    {
        string? filePath = item.FilePath;
        bool fileExists = TryGetExistingFile(item, out _);

        PreviewName.Text = item.FileName;
        PreviewStatus.Text = item.Subtitle;
        PreviewStatus.IsVisible = item.IsTask;
        PreviewDate.Text = item.DateTime == DateTime.MinValue ? string.Empty : item.DateTime.ToString("G");
        PreviewDateLabel.IsVisible = PreviewDate.IsVisible = true;
        PreviewFolder.Text = string.IsNullOrEmpty(filePath) ? string.Empty : Path.GetDirectoryName(filePath);
        PreviewFolderLabel.IsVisible = PreviewFolder.IsVisible = true;
        PreviewSize.Text = fileExists ? FileHelpers.GetFileSizeReadable(filePath!, ApplicationState.Settings.BinaryUnits) : string.Empty;
        PreviewSizeLabel.IsVisible = PreviewSize.IsVisible = !string.IsNullOrEmpty(PreviewSize.Text);
    }

    private static bool HasErrors(CaptureLibraryItem? item) =>
        item?.Task?.Status == TaskStatus.Failed && item.Task.Info?.Result?.IsError == true;

    private void OnShowErrorsClick(object? sender, RoutedEventArgs e) => _previewItem?.Task?.ShowErrorWindow();

    private void UpdatePreviewActions()
    {
        IReadOnlyList<CaptureLibraryItem> selected = _library.SelectedItems;
        CaptureLibraryItem? item = selected.Count == 1 ? selected[0] : null;
        bool single = item != null;
        bool anyFile = selected.Any(x => TryGetExistingFile(x, out _));
        bool anyWorking = selected.Any(x => x.Task?.IsWorking == true);
        bool fileExists = item != null && TryGetExistingFile(item, out _);

        // A failed upload shows the way to the error details first, so the abnormal state is obvious.
        ShowErrorsButton.IsVisible = single && HasErrors(item);
        EditButton.IsVisible = fileExists && item!.IsImage && !anyWorking;
        OpenButton.IsVisible = single;
        OpenButton.IsEnabled = fileExists;
        CopyButton.IsEnabled = anyFile;
        CopyFilePathButton.IsEnabled = selected.Any(x => !string.IsNullOrEmpty(x.FilePath));
        ShowInFolderButton.IsEnabled = selected.Count > 0 && TryGetExistingFile(selected[0], out _);
        ShareButton.IsVisible = fileExists && !anyWorking && CanShare(item!.FilePath!);
        CombineButton.IsVisible = !anyWorking && selected.Where(x => x.IsImage && TryGetExistingFile(x, out _)).Skip(1).Any();
        DeleteButton.IsEnabled = anyFile && !anyWorking;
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
            if (token.IsCancellationRequested || !ReferenceEquals(_previewItem, item))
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
        if (_previewItem is not { IsImage: true } item || PreviewImage.Source == null || !TryGetExistingFile(item, out string filePath) ||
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

    /// <summary>
    /// The menu of one card, or of several selected cards. Several cards show only the actions that act on every card.
    /// </summary>
    private IReadOnlyList<MainMenuEntry> BuildItemMenu(IReadOnlyList<CaptureLibraryItem> items)
    {
        CaptureLibraryItem item = items[0];
        UploadInfoStatus[] statuses = items.Select(x => new UploadInfoStatus(x.GetInfo())).ToArray();
        UploadInfoStatus status = statuses[0];
        string filePath = status.Info.FilePath ?? string.Empty;
        bool single = items.Count == 1;
        WorkerTask? task = single ? item.Task : null;
        bool isWorking = items.Any(x => x.Task?.IsWorking == true);
        bool isImage = single && status.IsImageFile && !isWorking;
        bool anyImage = !isWorking && statuses.Any(x => x.IsImageFile);
        bool anyFile = statuses.Any(x => x.IsFileExist);
        bool hasUrl = single && (status.IsURLExist || status.IsShortenedURLExist || status.IsThumbnailURLExist || status.IsDeletionURLExist);
        FeatureSupport ocrSupport = TaskFeatureSupport.Get(HotkeyType.OCR);
        FeatureSupport trimSupport = TaskFeatureSupport.Get(HotkeyType.VideoTrimmer);
        WorkerTask[] idleTasks = items.Select(x => x.Task).Where(x => x != null && !x.IsWorking).Cast<WorkerTask>().ToArray();

        return
        [
            new(Strings.MainWindow_Edit, AppIcons.Edit, () => Actions(items).EditImage(), isVisible: isImage,
                inputGesture: new KeyGesture(Key.E, KeyModifiers.Control)),
            new(Strings.MainWindow_EditImageInPhotoEditor, AppIcons.Layers, () => Actions(items).EditImageInPhotoEditor(), isVisible: anyImage),
            new(Strings.MainWindow_EditImageInPixelEditor, AppIcons.PixelEditor, () => Actions(items).EditImageInPixelEditor(), isVisible: anyImage),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Open, AppIcons.ExternalLink, () => Actions(items).OpenFile(), isVisible: single && status.IsFileExist,
                inputGesture: new KeyGesture(Key.Enter, KeyModifiers.Control)),
            new(Strings.MainWindow_ShowInFolder, AppIcons.FolderOpen, () => Actions(items).OpenFolder(), isVisible: status.IsFileExist,
                inputGesture: new KeyGesture(Key.Enter, KeyModifiers.Shift)),
            new(Strings.MainWindow_OpenLink, AppIcons.Link, createChildren: () => BuildOpenLinkMenu(item, status), isVisible: hasUrl),
            new(Strings.MainWindow_Copy, AppIcons.Copy, () => Actions(items).CopyImageOrFile(), isVisible: anyFile,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Control)),
            new(Strings.MainWindow_CopyFilePath, AppIcons.FilePath, () => Actions(items).CopyFilePath(), isVisible: statuses.Any(x => x.IsFilePathValid),
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift)),
            new(Strings.MainWindow_CopyAs, AppIcons.Copy, createChildren: () => BuildCopyAsMenu(items, statuses),
                isVisible: statuses.Any(x => x.IsFilePathValid || x.IsURLExist || x.IsShortenedURLExist || x.IsThumbnailURLExist || x.IsDeletionURLExist)),
            new(Strings.MainWindow_Share, AppIcons.Share, () => ShareItem(item),
                isVisible: single && status.IsFileExist && !isWorking && CanShare(filePath),
                inputGesture: new KeyGesture(Key.U, KeyModifiers.Control)),
            new(Strings.MainWindow_DownloadSelectedUrl, AppIcons.Download, () => Actions(items).Download(), isVisible: single && status.IsFileURL,
                inputGesture: new KeyGesture(Key.D, KeyModifiers.Control)),
            new(Strings.MainWindow_ShowQRCode, AppIcons.QrCode, () => Actions(items).ShowQRCode(), isVisible: single && status.IsURLExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_ResizeImage, AppIcons.Resize, () => Actions(items).ResizeImages(), isVisible: anyImage),
            new(Strings.MainWindow_CombineImagesDialog, AppIcons.Combine, createChildren: () => BuildCombineImagesMenu(items),
                isVisible: !isWorking && statuses.Count(x => x.IsImageFile) > 1),
            new(Strings.MainWindow_TrimVideo, AppIcons.Scissors, () => Actions(items).TrimVideo(), isVisible: single && status.IsVideoFile && !isWorking,
                isEnabled: trimSupport.IsSupported, toolTip: trimSupport.Reason),
            new(Strings.MainWindow_TrimAnimatedGif, AppIcons.Scissors, () => Actions(items).TrimAnimatedGif(),
                isVisible: single && status.IsFileExist && !isWorking && string.Equals(Path.GetExtension(filePath), ".gif", StringComparison.OrdinalIgnoreCase)),
            new(Strings.MainWindow_BeautifyImage, AppIcons.ImageBeautifier, () => Actions(items).BeautifyImage(), isVisible: isImage),
            new(Strings.MainWindow_AddImageEffects, AppIcons.MagicWand, () => Actions(items).AddImageEffects(), isVisible: isImage),
            new(Strings.MainWindow_PinToScreen, AppIcons.Pin, () => Actions(items).PinToScreen(), isVisible: isImage,
                inputGesture: new KeyGesture(Key.P, KeyModifiers.Control)),
            new(Strings.MainWindow_OCRImage, AppIcons.TextRecognition, () => Actions(items).OCRImage(), isVisible: isImage,
                isEnabled: ocrSupport.IsSupported, toolTip: ocrSupport.Reason),
            new(Strings.MainWindow_AnalyzeImage, AppIcons.Robot, () => Actions(items).AnalyzeImage(), isVisible: isImage),
            new(Strings.MainWindow_RunAction, AppIcons.Play, createChildren: () => BuildExternalActionsMenu(filePath),
                isVisible: single && status.IsFileExist && !isWorking && HasExternalActions(filePath)),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_StopUpload, AppIcons.CircleStop, () => StopTasks(items), isVisible: isWorking),
            new(Strings.MainWindow_ShowErrors, AppIcons.Warning, () => task?.ShowErrorWindow(), isVisible: single && HasErrors(item)),
            new(Strings.MainWindow_ShowResponse, AppIcons.FileText, () => Actions(items).ShowResponse(),
                isVisible: task != null && !isWorking && !string.IsNullOrEmpty(task.Info?.Result?.Response)),
            new(Strings.MainWindow_RemoveFromList, AppIcons.ClearList, () => RemoveTasks(idleTasks), isVisible: idleTasks.Length > 0),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Delete, AppIcons.Trash, () => DeleteItems(items), isVisible: anyFile && !isWorking,
                inputGesture: new KeyGesture(Key.Delete))
        ];
    }

    private IReadOnlyList<MainMenuEntry> BuildCombineImagesMenu(IReadOnlyList<CaptureLibraryItem> items) =>
    [
        new(Strings.MainWindow_Horizontally, AppIcons.Columns, () => Actions(items).CombineImages(ImageOrientation.Horizontal)),
        new(Strings.MainWindow_Vertically, AppIcons.Rows, () => Actions(items).CombineImages(ImageOrientation.Vertical))
    ];

    private IReadOnlyList<MainMenuEntry> BuildOpenLinkMenu(CaptureLibraryItem item, UploadInfoStatus status) =>
    [
        new(Strings.MainWindow_Url, AppIcons.Link, () => Actions([item]).OpenURL(), isVisible: status.IsURLExist),
        new(Strings.MainWindow_ShortenedUrl, AppIcons.ShortLink, () => Actions([item]).OpenShortenedURL(), isVisible: status.IsShortenedURLExist),
        new(Strings.MainWindow_ThumbnailUrl, AppIcons.Image, () => Actions([item]).OpenThumbnailURL(), isVisible: status.IsThumbnailURLExist),
        new(Strings.MainWindow_DeletionUrl, AppIcons.Trash, () => Actions([item]).OpenDeletionURL(), isVisible: status.IsDeletionURLExist)
    ];

    // Entries for the content of one file show for one card only. Paths, names and links copy for every selected card.
    private IReadOnlyList<MainMenuEntry> BuildCopyAsMenu(IReadOnlyList<CaptureLibraryItem> items, UploadInfoStatus[] statuses)
    {
        bool single = items.Count == 1;
        UploadInfoStatus status = statuses[0];
        bool anyUrl = statuses.Any(x => x.IsURLExist);
        bool anyImageUrl = statuses.Any(x => x.IsImageURL);
        bool anyLinkedImage = statuses.Any(x => x.IsImageURL && x.IsThumbnailURLExist);
        bool anyPath = statuses.Any(x => x.IsFilePathValid);

        List<MainMenuEntry> entries =
        [
            new(Strings.MainWindow_File, AppIcons.File, () => Actions(items).CopyFile(), isVisible: statuses.Any(x => x.IsFileExist),
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Shift)),
            new(Strings.MainWindow_Image, AppIcons.Image, () => Actions(items).CopyImage(), isVisible: single && status.IsImageFile,
                inputGesture: new KeyGesture(Key.C, KeyModifiers.Alt)),
            new(Strings.MainWindow_ImageDimensions, AppIcons.Ruler, () => Actions(items).CopyImageDimensions(), isVisible: single && status.IsImageFile),
            new(Strings.MainWindow_Text, AppIcons.FileText, () => Actions(items).CopyText(), isVisible: single && status.IsTextFile),
            new(Strings.MainWindow_ThumbnailFile, AppIcons.FileImage, () => Actions(items).CopyThumbnailFile(), isVisible: single && status.IsThumbnailFileExist),
            new(Strings.MainWindow_ThumbnailImage, AppIcons.Images, () => Actions(items).CopyThumbnailImage(), isVisible: single && status.IsThumbnailFileExist),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_Url, AppIcons.Link, () => Actions(items).CopyURL(), isVisible: anyUrl),
            new(Strings.MainWindow_ShortenedUrl, AppIcons.ShortLink, () => Actions(items).CopyShortenedURL(), isVisible: statuses.Any(x => x.IsShortenedURLExist)),
            new(Strings.MainWindow_ThumbnailUrl, AppIcons.Image, () => Actions(items).CopyThumbnailURL(), isVisible: statuses.Any(x => x.IsThumbnailURLExist)),
            new(Strings.MainWindow_DeletionUrl, AppIcons.Trash, () => Actions(items).CopyDeletionURL(), isVisible: statuses.Any(x => x.IsDeletionURLExist)),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_HtmlLink, AppIcons.Code, () => Actions(items).CopyHTMLLink(), isVisible: anyUrl),
            new(Strings.MainWindow_HtmlImage, AppIcons.FileCode, () => Actions(items).CopyHTMLImage(), isVisible: anyImageUrl),
            new(Strings.MainWindow_HtmlLinkedImage, AppIcons.Braces, () => Actions(items).CopyHTMLLinkedImage(), isVisible: anyLinkedImage),
            new(Strings.MainWindow_ForumLink, AppIcons.Message, () => Actions(items).CopyForumLink(), isVisible: anyUrl),
            new(Strings.MainWindow_ForumImage, AppIcons.Messages, () => Actions(items).CopyForumImage(), isVisible: anyImageUrl),
            new(Strings.MainWindow_ForumLinkedImage, AppIcons.MessageShare, () => Actions(items).CopyForumLinkedImage(), isVisible: anyLinkedImage),
            new(Strings.MainWindow_MarkdownLink, AppIcons.Link, () => Actions(items).CopyMarkdownLink(), isVisible: anyUrl),
            new(Strings.MainWindow_MarkdownImage, AppIcons.Image, () => Actions(items).CopyMarkdownImage(), isVisible: anyImageUrl),
            new(Strings.MainWindow_MarkdownLinkedImage, AppIcons.Images, () => Actions(items).CopyMarkdownLinkedImage(), isVisible: anyLinkedImage),
            MainMenuEntry.Separator(),
            new(Strings.MainWindow_FileName, AppIcons.File, () => Actions(items).CopyFileName(), isVisible: anyPath),
            new(Strings.MainWindow_FileNameWithExtension, AppIcons.Files, () => Actions(items).CopyFileNameWithExtension(), isVisible: anyPath),
            new(Strings.MainWindow_Folder, AppIcons.Folder, () => Actions(items).CopyFolder(), isVisible: anyPath)
        ];

        if (anyUrl && ApplicationState.Settings.ClipboardContentFormats?.Count > 0)
        {
            entries.Add(MainMenuEntry.Separator());
            foreach (ClipboardFormat format in ApplicationState.Settings.ClipboardContentFormats)
            {
                string pattern = format.Format;
                entries.Add(new(format.Description, AppIcons.ClipboardCopy, () => Actions(items).CopyCustomFormat(pattern)));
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

    /// <summary>Points the item actions at the captures. The actions read the files and the links of the captures again on each call.</summary>
    private UploadInfoManager Actions(IReadOnlyList<CaptureLibraryItem> items)
    {
        _actions.UpdateSelectedItems(items.Select(x => x.GetInfo()));
        return _actions;
    }

    private void RunDefaultAction(CaptureLibraryItem item)
    {
        if (item.IsImage && item.Task?.IsWorking != true) Actions([item]).EditImage();
        else Actions([item]).OpenFile();
    }

    private void OnEditClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.EditImage());
    private void OnOpenClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.OpenFile());
    private void OnCopyClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.CopyImageOrFile());
    private void OnCopyFilePathClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.CopyFilePath());
    private void OnShowInFolderClick(object? sender, RoutedEventArgs e) => WithSelected(x => x.OpenFolder());
    private void OnShareClick(object? sender, RoutedEventArgs e)
    {
        if (_previewItem != null) ShareItem(_previewItem);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e) => DeleteItems(_library.SelectedItems);

    private void OnCombineClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<CaptureLibraryItem> selected = _library.SelectedItems;
        if (selected.Count < 2) return;

        _menuPresenter.TryOpenContextMenu(_menuPresenter.BuildContextMenu(BuildCombineImagesMenu(selected)), CombineButton,
            PlacementMode.BottomEdgeAlignedLeft);
    }

    private void WithSelected(Action<UploadInfoManager> action)
    {
        IReadOnlyList<CaptureLibraryItem> selected = _library.SelectedItems;
        if (selected.Count > 0) action(Actions(selected));
    }

    private void ShareItem(CaptureLibraryItem item)
    {
        if (CanShare(item.FilePath ?? string.Empty)) Actions([item]).Upload();
    }

    private static void StopTasks(IReadOnlyList<CaptureLibraryItem> items)
    {
        foreach (WorkerTask task in items.Select(x => x.Task).Where(x => x?.IsWorking == true).Cast<WorkerTask>())
        {
            task.Stop();
        }
    }

    private static void RemoveTasks(IReadOnlyList<WorkerTask> tasks)
    {
        foreach (WorkerTask task in tasks)
        {
            // A removed task stays removed after a restart, so the tray recent items list forgets the task too.
            TaskManager.RecentManager.Remove(task);
            TaskManager.Remove(task);
        }
    }

    /// <summary>Deletes the files of the cards after one confirmation. Cards of running tasks keep the files.</summary>
    private void DeleteItems(IReadOnlyList<CaptureLibraryItem> items)
    {
        if (items.Any(x => x.Task?.IsWorking == true)) return;

        CaptureLibraryItem[] deletable = items.Where(x => TryGetExistingFile(x, out _)).ToArray();
        if (deletable.Length == 0 || !TaskHelpers.ConfirmFileDelete(deletable.Length)) return;

        foreach (CaptureLibraryItem item in deletable)
        {
            string filePath = item.FilePath!;
            // The card stays when the system could not delete the file.
            if (!FileHelpers.DeleteFile(filePath, true)) continue;
            TaskManager.RecentManager.RemoveFile(filePath);

            // Only the file is deleted. The history item stays, so upload links and deletion links are kept.
            // The library forgets the file first, so a failed task card does not bring back the history card of the deleted file.
            _library.RemoveFile(filePath);
            if (item.Task != null) TaskManager.Remove(item.Task);
        }
    }

    #endregion Preview and actions

    #region Window

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchTextBox.IsFocused && !string.IsNullOrEmpty(SearchTextBox.Text))
        {
            SearchTextBox.Text = string.Empty;
        }
        else if (e.Key == Key.Escape && _library.SelectedItems.Count > 1)
        {
            _library.SelectOnly(_library.CurrentItem);
        }
        else if (e.Key == Key.Escape)
        {
            Close();
        }
        else if (e.Key == Key.F && GetShortcutModifiers(e.KeyModifiers) == KeyModifiers.Control)
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
        }
        else if (e.Key == Key.V && GetShortcutModifiers(e.KeyModifiers) == KeyModifiers.Control)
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
        // Over another image card, the card shows the drop zones that combine the two images.
        if (_dragStarted)
        {
            CaptureLibraryItem? target = GetItem(e.Source);
            SetCombineTarget(CanCombine(_dragItem, target) ? target : null);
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
            SetCombineTarget(null);
            e.DragEffects = DragDropEffects.None;
            return;
        }

        UploadManager.DragDropUpload(e.DataTransfer);
    }

    private void OnCombineImagesDragEnter(object? sender, DragEventArgs e) => UpdateCombineImagesDragZone(sender, e, true);

    private void OnCombineImagesDragOver(object? sender, DragEventArgs e) => UpdateCombineImagesDragZone(sender, e, true);

    private void OnCombineImagesDragLeave(object? sender, DragEventArgs e) => UpdateCombineImagesDragZone(sender, e, false);

    private void UpdateCombineImagesDragZone(object? sender, DragEventArgs e, bool isDragOver)
    {
        bool canCombine = CanCombine(_dragItem, GetItem(sender));
        if (sender is Border border) border.Classes.Set("drag-over", isDragOver && canCombine);
        e.DragEffects = canCombine ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnCombineImagesDrop(object? sender, DragEventArgs e)
    {
        CaptureLibraryItem? source = _dragItem;
        CaptureLibraryItem? target = GetItem(sender);
        if (sender is Border dropZone) dropZone.Classes.Set("drag-over", false);

        if (sender is Border { Tag: string orientationName } && CanCombine(source, target) &&
            Enum.TryParse(orientationName, out ImageOrientation orientation))
        {
            // The dragged image comes first, like the task list of ShareX.
            try
            {
                Actions([source!, target!]).CombineImages(orientation);
                e.DragEffects = DragDropEffects.Copy;
            }
            catch (Exception ex)
            {
                DebugHelper.WriteException(ex);
                e.DragEffects = DragDropEffects.None;
            }
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }

        SetCombineTarget(null);
        e.Handled = true;
    }

    private static bool CanCombine(CaptureLibraryItem? source, CaptureLibraryItem? target) =>
        source != null && target != null && !ReferenceEquals(source, target) &&
        source.IsImage && target.IsImage && TryGetExistingFile(source, out _) && TryGetExistingFile(target, out _);

    private void SetCombineTarget(CaptureLibraryItem? target)
    {
        if (ReferenceEquals(_combineTarget, target)) return;
        if (_combineTarget != null) _combineTarget.IsCombineTarget = false;
        _combineTarget = target;
        if (target != null) target.IsCombineTarget = true;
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
        // Desktop session shutdown and an application quit (Command+Q or the Dock's Quit on macOS, which ask the application
        // lifetime to shut down) must close the window, even when ordinary closing hides it in the tray.
        if (e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
        {
            _allowClose = true;
        }

        if (!_allowClose && ApplicationState.IsTrayUsable)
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
            OnPropertyChanged(nameof(TitleBarContentMargin));
            WindowFrame.BorderThickness = new Thickness(IsWindowMaximized || UsesSystemWindowButtons ? 0 : WindowFrameThickness);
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
