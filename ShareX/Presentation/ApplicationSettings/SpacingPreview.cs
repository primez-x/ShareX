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
using Avalonia.Layout;
using ShareX.AvaloniaUI.Theming;
using System.Collections.Generic;
using System.Linq;

namespace ShareX;

/// <summary>
/// A non-interactive copy of a main window menu or the tools menu (picked by <see cref="Area"/>), drawn with the
/// same style classes as the real ones so spacing changes show up as they are made.
/// </summary>
internal sealed class SpacingPreview : UserControl
{
    private const int MenuEntryCount = 7;

    public static readonly StyledProperty<SpacingArea> AreaProperty =
        AvaloniaProperty.Register<SpacingPreview, SpacingArea>(nameof(Area));

    private readonly Dictionary<SpacingArea, Control> _parts = new();

    public SpacingArea Area
    {
        get => GetValue(AreaProperty);
        set => SetValue(AreaProperty, value);
    }

    public SpacingPreview()
    {
        IsHitTestVisible = false;
        Focusable = false;

        IReadOnlyList<MainMenuEntry> entries = new MainMenuBuilder().BuildMoreMenu().Where(x => x.IsVisible).ToArray();

        // All parts share one cell and only the selected one is visible, so the preview is as tall as that part.
        Panel layout = new()
        {
            HorizontalAlignment = HorizontalAlignment.Left
        };

        if (entries.FirstOrDefault(x => x.CreateChildren != null)?.CreateChildren is { } createMenu)
        {
            _parts[SpacingArea.Menus] = CreateMenu(createMenu());
        }

        if (entries.FirstOrDefault(x => x.CreateCategories != null)?.CreateCategories is { } createCategories)
        {
            _parts[SpacingArea.ToolMenus] = CreateToolMenu(createCategories());
        }

        foreach (Control part in _parts.Values)
        {
            layout.Children.Add(part);
        }

        Content = layout;
        UpdateVisiblePart();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == AreaProperty)
        {
            UpdateVisiblePart();
        }
    }

    private void UpdateVisiblePart()
    {
        foreach ((SpacingArea area, Control part) in _parts)
        {
            part.IsVisible = area == Area;
        }
    }

    private static Control CreateMenu(IReadOnlyList<MainMenuEntry> entries)
    {
        ContextMenu menu = new()
        {
            VerticalAlignment = VerticalAlignment.Top,
            Focusable = false
        };

        foreach (MainMenuEntry entry in entries.Where(x => x.IsVisible).Take(MenuEntryCount))
        {
            if (entry.IsSeparator)
            {
                menu.Items.Add(new Separator { Classes = { "compact-menu-separator" } });
                continue;
            }

            MenuItem item = new()
            {
                Header = entry.Header,
                InputGesture = entry.InputGesture,
                Classes = { "compact-menu-item" },
                Focusable = false
            };

            if (!string.IsNullOrEmpty(entry.Icon))
            {
                item.Icon = MainMenuPresenter.CreateAccentMenuIcon(entry.Icon, 16);
            }

            // An empty placeholder child draws the submenu arrow without building the real submenu.
            if (entry.CreateChildren != null || entry.CreateCategories != null)
            {
                item.Items.Add(new MenuItem());
            }

            menu.Items.Add(item);
        }

        return menu;
    }

    private static Control CreateToolMenu(IReadOnlyList<MainMenuCategory> categories)
    {
        // The first category plus the start of the second one shows headers, buttons and the separator between them.
        List<MainMenuCategory> preview = categories.Take(1).ToList();
        if (categories.Count > 1)
        {
            preview.Add(new MainMenuCategory(categories[1].Header, categories[1].Entries.Take(3).ToArray()));
        }

        StackPanel content = new()
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        MainMenuPresenter.PopulateGridMenuCategories(content, preview, isEditing: false, execute: _ => { });

        FlyoutPresenter presenter = new()
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Left,
            Focusable = false
        };
        presenter.Classes.Add("tool-grid-flyout");
        return presenter;
    }
}
