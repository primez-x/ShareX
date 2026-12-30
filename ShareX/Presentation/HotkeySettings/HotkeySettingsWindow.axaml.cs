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

using Avalonia.Controls;
using Avalonia.Input;
using ShareX.AvaloniaUI.Theming;
using System;

namespace ShareX;

public partial class HotkeySettingsWindow : Window
{
    public HotkeySettingsWindow()
    {
        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        AddHandler(WindowOpenedEvent, (_, _) => FitMinWidthToToolbar());
        KeyDown += OnWindowKeyDown;
    }

    public HotkeySettingsWindow(HotkeySettingsViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    // Translated toolbar labels can be wider than the default window, which cuts off the Reset button.
    // WindowOpenedEvent is raised before the window is sized and centered, so raising MinWidth here opens the window wide enough.
    private void FitMinWidthToToolbar()
    {
        ApplyStyling();
        MinWidth = Math.Max(MinWidth, Editor.MeasureToolbarWidth());
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
