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
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System;

namespace ShareX;

internal enum CaptureCardSelectionKind
{
    Select,
    Add,
    Remove
}

internal sealed class CaptureCardSelectionEventArgs(CaptureCardSelectionKind kind) : RoutedEventArgs(CaptureCard.SelectionRequestedEvent)
{
    public CaptureCardSelectionKind Kind { get; } = kind;
}

/// <summary>
/// A card of the capture library. Screen readers and UI Automation read the selection state of the card
/// and can select the card, add the card to the selection or remove the card from the selection.
/// </summary>
internal sealed class CaptureCard : Button
{
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<CaptureCard, bool>(nameof(IsSelected));

    public static readonly RoutedEvent<CaptureCardSelectionEventArgs> SelectionRequestedEvent =
        RoutedEvent.Register<CaptureCard, CaptureCardSelectionEventArgs>(nameof(SelectionRequested), RoutingStrategies.Bubble);

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public event EventHandler<CaptureCardSelectionEventArgs>? SelectionRequested
    {
        add => AddHandler(SelectionRequestedEvent, value);
        remove => RemoveHandler(SelectionRequestedEvent, value);
    }

    // The card uses the button theme and the Button.capture-card styles.
    protected override Type StyleKeyOverride => typeof(Button);

    protected override AutomationPeer OnCreateAutomationPeer() => new CaptureCardAutomationPeer(this);

    private sealed class CaptureCardAutomationPeer : ButtonAutomationPeer, ISelectionItemProvider
    {
        public CaptureCardAutomationPeer(CaptureCard owner) : base(owner)
        {
            owner.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsSelectedProperty)
                {
                    RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, e.OldValue, e.NewValue);
                }
            };
        }

        public bool IsSelected => ((CaptureCard)Owner).IsSelected;

        public ISelectionProvider? SelectionContainer => null;

        public void Select() => Request(CaptureCardSelectionKind.Select);

        public void AddToSelection() => Request(CaptureCardSelectionKind.Add);

        public void RemoveFromSelection() => Request(CaptureCardSelectionKind.Remove);

        private void Request(CaptureCardSelectionKind kind)
        {
            EnsureEnabled();
            Owner.RaiseEvent(new CaptureCardSelectionEventArgs(kind));
        }
    }
}
