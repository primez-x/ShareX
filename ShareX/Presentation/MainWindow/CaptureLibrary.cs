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
using ShareX.HelpersLib;
using ShareX.HistoryLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ShareX;

internal enum CaptureLibraryFilter
{
    All,
    Images,
    Videos,
    OtherFiles
}

/// <summary>
/// The data of the main window library: history items that have an existing local file, newest first, one card per file,
/// loaded in batches. In-session tasks that run or failed show above the history items.
/// History and task changes update the library live.
/// </summary>
internal sealed class CaptureLibrary : IDisposable
{
    private const int PageSize = 200;
    private const int BatchSize = 120;

    private readonly ThumbnailGallery<CaptureLibraryItem> _gallery = new();
    private readonly HashSet<string> _historyPaths = new(StringComparer.OrdinalIgnoreCase);

    // History items of files that a task card shows. The history card returns when the last task card of the file goes away.
    private readonly Dictionary<string, HistoryItem> _historyBehindTasks = new(StringComparer.OrdinalIgnoreCase);

    // Selection keys of the selected cards. The keys outlive the cards, so the selection survives replaced cards,
    // new batches and virtualized rows.
    private readonly HashSet<string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private string? _anchor;
    private string? _current;
    private int _thumbnailWidth;
    private int _thumbnailHeight;
    private long _cursor;
    private bool _hasMore;
    private bool _loading;
    private int _version;
    private bool _disposed;

    public CaptureLibrary()
    {
        TaskManager.TaskAdded += OnTaskEvent;
        TaskManager.TaskRemoved += OnTaskEvent;
        TaskManager.TaskChanged += OnTaskEvent;
        HistoryManagerSQLite.HistoryChanged += OnHistoryChanged;
    }

    public ThumbnailGallery<CaptureLibraryItem> Gallery => _gallery;
    public IReadOnlyList<CaptureLibraryItem> Items => _gallery.Items;
    public string Search { get; private set; } = string.Empty;
    public CaptureLibraryFilter Filter { get; private set; }
    public bool IsLoaded { get; private set; }
    public bool HasMore => _hasMore;
    public bool HasSearchOrFilter => Search.Length > 0 || Filter != CaptureLibraryFilter.All;

    /// <summary>Raised on the UI thread after items were added, removed or loaded.</summary>
    public event Action? ItemsChanged;

    /// <summary>Raised on the UI thread after the selection changed.</summary>
    public event Action? SelectionChanged;

    private CaptureLibraryItem[]? _selectedItemsCache;

    /// <summary>The selected cards in library order. Only loaded cards count, so the count and the bulk actions agree.</summary>
    public IReadOnlyList<CaptureLibraryItem> SelectedItems =>
        _selectedItemsCache ??= _gallery.Items.Where(x => x.IsSelected).ToArray();

    /// <summary>The card that was selected or toggled last, or the first selected card.</summary>
    public CaptureLibraryItem? CurrentItem => FindByKey(_current) ?? _gallery.Items.FirstOrDefault(x => x.IsSelected);

    public Task ReloadAsync(string search, CaptureLibraryFilter filter, int thumbnailWidth, int thumbnailHeight)
    {
        search = search.Trim();

        // A new search or filter keeps only the selected cards that still match.
        HashSet<string> kept = new(_gallery.Items
            .Where(x => x.IsSelected && x.SelectionKey != null && Matches(x, search, filter))
            .Select(x => x.SelectionKey!), StringComparer.OrdinalIgnoreCase);
        _selection.IntersectWith(kept);
        if (_anchor != null && !_selection.Contains(_anchor)) _anchor = null;
        if (_current != null && !_selection.Contains(_current)) _current = null;

        Search = search;
        Filter = filter;
        _thumbnailWidth = thumbnailWidth;
        _thumbnailHeight = thumbnailHeight;
        _version++;
        _gallery.Clear();
        _historyPaths.Clear();
        _historyBehindTasks.Clear();
        _cursor = 0;
        _hasMore = true;
        _loading = false;
        IsLoaded = false;

        foreach (WorkerTask task in TaskManager.Tasks.ToArray())
        {
            SyncTask(task);
        }

        _selectedItemsCache = null;
        ItemsChanged?.Invoke();
        return LoadMoreAsync();
    }

    public async Task LoadMoreAsync()
    {
        if (_disposed || _loading || !_hasMore) return;

        HistoryManagerSQLite? manager = ApplicationState.HistoryManager;
        int version = _version;
        string search = Search;
        CaptureLibraryFilter filter = Filter;
        long cursor = _cursor;
        HashSet<string> knownPaths = new(_historyPaths, StringComparer.OrdinalIgnoreCase);
        _loading = true;

        try
        {
            HistoryBatch batch = manager == null
                ? new HistoryBatch([], cursor, false)
                : await Task.Run(() => ReadBatch(manager, cursor, search, filter, knownPaths));

            if (version != _version || _disposed) return;

            _cursor = batch.Cursor;
            _hasMore = batch.HasMore;

            foreach (HistoryItem item in batch.Items)
            {
                if (_historyPaths.Add(item.FilePath) && !HideBehindTask(item))
                {
                    _gallery.Add(CreateCard(item));
                }
            }

            SyncTasks();
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e);
            if (version == _version) _hasMore = false;
        }
        finally
        {
            if (version == _version && !_disposed)
            {
                _loading = false;
                IsLoaded = true;
                _selectedItemsCache = null;
                ItemsChanged?.Invoke();
            }
        }
    }

    private static HistoryBatch ReadBatch(HistoryManagerSQLite manager, long cursor, string search, CaptureLibraryFilter filter,
        HashSet<string> knownPaths)
    {
        List<HistoryItem> result = [];

        while (result.Count < BatchSize)
        {
            List<HistoryItem> page = manager.GetFileHistoryPage(cursor, PageSize, search);
            if (page.Count == 0) return new HistoryBatch(result, cursor, false);

            cursor = page[^1].Id;

            // Pages are newest first, so the first item of a file path is the newest item of that file.
            foreach (HistoryItem item in page)
            {
                if (MatchesFilter(item.FilePath, filter) && knownPaths.Add(item.FilePath) && File.Exists(item.FilePath))
                {
                    result.Add(item);
                }
            }

            if (page.Count < PageSize) return new HistoryBatch(result, cursor, false);
        }

        return new HistoryBatch(result, cursor, true);
    }

    public static bool MatchesFilter(string? filePath, CaptureLibraryFilter filter) => filter switch
    {
        CaptureLibraryFilter.Images => FileHelpers.IsImageFile(filePath),
        CaptureLibraryFilter.Videos => FileHelpers.IsVideoFile(filePath),
        CaptureLibraryFilter.OtherFiles => !FileHelpers.IsImageFile(filePath) && !FileHelpers.IsVideoFile(filePath),
        _ => true
    };

    private bool Matches(string? fileName, string? filePath, IDictionary<string, string>? tags = null) =>
        Matches(Search, Filter, fileName, filePath, tags);

    private static bool Matches(CaptureLibraryItem item, string search, CaptureLibraryFilter filter) => item.History != null
        ? Matches(search, filter, item.History.FileName, item.History.FilePath, item.History.Tags)
        : Matches(search, filter, item.Task?.Info?.FileName, item.Task?.Info?.FilePath);

    private static bool Matches(string search, CaptureLibraryFilter filter, string? fileName, string? filePath,
        IDictionary<string, string>? tags = null) =>
        MatchesFilter(filePath ?? fileName, filter) &&
        (search.Length == 0 ||
            fileName?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
            filePath?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
            tags?.Values.Any(x => x?.Contains(search, StringComparison.OrdinalIgnoreCase) == true) == true);

    private CaptureLibraryItem CreateCard(HistoryItem history) =>
        ApplySelection(new CaptureLibraryItem(history, _thumbnailWidth, _thumbnailHeight));

    private CaptureLibraryItem CreateCard(WorkerTask task) =>
        ApplySelection(new CaptureLibraryItem(task, _thumbnailWidth, _thumbnailHeight));

    private CaptureLibraryItem ApplySelection(CaptureLibraryItem item)
    {
        item.IsSelected = item.SelectionKey is { } key && _selection.Contains(key);
        return item;
    }

    #region Selection

    /// <summary>Selects one card, or nothing when the card is null. The card becomes the anchor of a range.</summary>
    public void SelectOnly(CaptureLibraryItem? item)
    {
        _selection.Clear();
        _anchor = _current = item?.SelectionKey;
        if (_anchor != null) _selection.Add(_anchor);
        UpdateSelection();
    }

    /// <summary>Adds the card to the selection or removes the card from the selection, like Ctrl+click.</summary>
    public void Toggle(CaptureLibraryItem item)
    {
        if (item.SelectionKey is not { } key) return;
        if (!_selection.Remove(key)) _selection.Add(key);
        _anchor = _current = key;
        UpdateSelection();
    }

    /// <summary>Adds the card to the selection. The anchor of a range stays.</summary>
    public void AddToSelection(CaptureLibraryItem item)
    {
        if (item.SelectionKey is not { } key) return;
        _selection.Add(key);
        _anchor ??= key;
        _current = key;
        UpdateSelection();
    }

    /// <summary>Removes the card from the selection. The anchor of a range stays.</summary>
    public void RemoveFromSelection(CaptureLibraryItem item)
    {
        if (item.SelectionKey is not { } key || !_selection.Remove(key)) return;
        if (string.Equals(_current, key, StringComparison.OrdinalIgnoreCase)) _current = null;
        UpdateSelection();
    }

    /// <summary>Selects the cards from the anchor to the card, like Shift+click. Additive keeps the other selected cards, like Ctrl+Shift+click.</summary>
    public void SelectRange(CaptureLibraryItem item, bool additive)
    {
        int anchorIndex = FindByKey(_anchor) is { } anchor ? _gallery.IndexOf(anchor) : -1;
        int index = _gallery.IndexOf(item);
        if (anchorIndex < 0 || index < 0)
        {
            SelectOnly(item);
            return;
        }

        if (!additive) _selection.Clear();
        for (int i = Math.Min(anchorIndex, index); i <= Math.Max(anchorIndex, index); i++)
        {
            if (_gallery.Items[i].SelectionKey is { } key) _selection.Add(key);
        }

        _current = item.SelectionKey;
        UpdateSelection();
    }

    /// <summary>Selects every loaded card. Cards that load later are not selected.</summary>
    public void SelectAll()
    {
        foreach (CaptureLibraryItem item in _gallery.Items)
        {
            if (item.SelectionKey is { } key) _selection.Add(key);
        }

        UpdateSelection();
    }

    private CaptureLibraryItem? FindByKey(string? key) => key == null ? null :
        _gallery.Items.FirstOrDefault(x => string.Equals(x.SelectionKey, key, StringComparison.OrdinalIgnoreCase));

    private void UpdateSelection()
    {
        foreach (CaptureLibraryItem item in _gallery.Items)
        {
            ApplySelection(item);
        }

        _selectedItemsCache = null;
        SelectionChanged?.Invoke();
    }

    #endregion Selection

    // Before the first load, the library has no items to update. The first load reads the tasks and the history.
    private bool IsStarted => _version > 0 && !_disposed;

    private void OnTaskEvent(WorkerTask task) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsStarted) return;
        SyncTask(task);
        _selectedItemsCache = null;
        ItemsChanged?.Invoke();
    });

    private void SyncTasks()
    {
        foreach (CaptureLibraryItem item in _gallery.Items.Where(x => x.Task != null).ToArray())
        {
            SyncTask(item.Task!);
        }
    }

    /// <summary>Adds, updates or removes the card of a task, so the library shows only tasks that run or failed.</summary>
    private void SyncTask(WorkerTask task)
    {
        CaptureLibraryItem? item = _gallery.Items.FirstOrDefault(x => ReferenceEquals(x.Task, task));
        bool show = !_disposed && TaskManager.Tasks.Contains(task) && ShouldShowTask(task);

        string? filePath = task.Info?.FilePath;

        if (show && item == null)
        {
            _gallery.Insert(0, CreateCard(task));
        }
        else if (!show && item != null)
        {
            _gallery.Remove(item);

            // The task card covered the history card of the same file. Show the history card again.
            if (!string.IsNullOrEmpty(filePath) && !HasTaskCard(filePath) && _historyBehindTasks.Remove(filePath, out HistoryItem? hidden))
            {
                _gallery.Insert(TaskCount, CreateCard(hidden));
            }
        }
        else
        {
            item?.RefreshTask();
        }

        // A task card shows the file with the progress or the errors, so the history card of the same file is hidden.
        if (show && !string.IsNullOrEmpty(filePath))
        {
            CaptureLibraryItem? historyCard = _gallery.Items.FirstOrDefault(x => x.History != null &&
                string.Equals(x.History.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (historyCard != null)
            {
                _historyBehindTasks[filePath] = historyCard.History!;
                _gallery.Remove(historyCard);
            }
        }
    }

    private bool HideBehindTask(HistoryItem item)
    {
        bool taskShows = HasTaskCard(item.FilePath);

        if (taskShows)
        {
            _historyBehindTasks[item.FilePath] = item;
        }

        return taskShows;
    }

    private bool HasTaskCard(string filePath) =>
        _gallery.Items.Any(x => string.Equals(x.Task?.Info?.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes the cards of a deleted file. The history items stay, so upload links and deletion links are kept.</summary>
    public void RemoveFile(string filePath)
    {
        _historyBehindTasks.Remove(filePath);
        _selection.Remove(filePath);

        foreach (CaptureLibraryItem item in _gallery.Items.Where(x => x.History != null &&
            string.Equals(x.History.FilePath, filePath, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            _gallery.Remove(item);
        }

        _selectedItemsCache = null;
        ItemsChanged?.Invoke();
    }

    private bool ShouldShowTask(WorkerTask task)
    {
        TaskInfo? info = task.Info;
        if (info == null || !Matches(info.FileName, info.FilePath)) return false;
        return task.IsBusy || task.Status == TaskStatus.Failed;
    }

    private int TaskCount => _gallery.Items.TakeWhile(x => x.IsTask).Count();

    private void OnHistoryChanged(object? sender, HistoryChangedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsStarted || !ReferenceEquals(sender, ApplicationState.HistoryManager)) return;

        foreach (HistoryItem item in e.Items.OrderBy(x => x.Id))
        {
            // Keep the history item behind a task card current, so the card that returns later is correct.
            if (!string.IsNullOrEmpty(item.FilePath) && _historyBehindTasks.TryGetValue(item.FilePath, out HistoryItem? hidden) &&
                (hidden.Id == item.Id || e.Kind == HistoryChangeKind.Added))
            {
                if (e.Kind == HistoryChangeKind.Deleted) _historyBehindTasks.Remove(item.FilePath);
                else _historyBehindTasks[item.FilePath] = item;
                continue;
            }

            // An added item replaces the older card of the same file.
            CaptureLibraryItem? existing = _gallery.Items.FirstOrDefault(x => x.History != null &&
                (x.History.Id == item.Id || (e.Kind == HistoryChangeKind.Added &&
                    string.Equals(x.History.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase))));

            // The library does not show edited items that are not loaded yet. The items show when the batch loads.
            if (existing == null && e.Kind != HistoryChangeKind.Added) continue;

            int index = existing == null ? 0 : _gallery.IndexOf(existing);

            if (existing != null)
            {
                _historyPaths.Remove(existing.History!.FilePath);
                _gallery.Remove(existing);
            }

            if (e.Kind == HistoryChangeKind.Deleted) continue;

            // An added item is the newest item, so the card goes to the top, below the task cards. An edited item keeps the position.
            if (e.Kind == HistoryChangeKind.Added) index = TaskCount;

            if (!string.IsNullOrEmpty(item.FilePath) && Matches(item.FileName, item.FilePath, item.Tags) && File.Exists(item.FilePath) &&
                _historyPaths.Add(item.FilePath) && !HideBehindTask(item))
            {
                _gallery.Insert(index, CreateCard(item));
            }
        }

        SyncTasks();
        _selectedItemsCache = null;
        ItemsChanged?.Invoke();
    });

    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        TaskManager.TaskAdded -= OnTaskEvent;
        TaskManager.TaskRemoved -= OnTaskEvent;
        TaskManager.TaskChanged -= OnTaskEvent;
        HistoryManagerSQLite.HistoryChanged -= OnHistoryChanged;
        _gallery.Dispose();
    }

    private sealed record HistoryBatch(List<HistoryItem> Items, long Cursor, bool HasMore);
}
