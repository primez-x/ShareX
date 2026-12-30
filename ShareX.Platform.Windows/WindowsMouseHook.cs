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

using ShareX.Platform.Windows.Native;
using System;
using System.Diagnostics;

namespace ShareX.Platform.Windows;

/// <summary>A WH_MOUSE_LL hook. The callback only hands values to the listener; it never waits for the UI.</summary>
internal sealed unsafe class WindowsMouseHook : IDisposable
{
    private const int SM_SWAPBUTTON = 23;

    private readonly IGlobalMouseListener listener;
    private readonly LowLevelHook hook;

    public WindowsMouseHook(IGlobalMouseListener listener)
    {
        this.listener = listener;
        hook = new LowLevelHook(LowLevelHook.WH_MOUSE_LL, OnMouseInput, "ShareX mouse hook");
    }

    private bool OnMouseInput(uint message, IntPtr data)
    {
        // The POINT is the first field of MSLLHOOKSTRUCT.
        Win32.POINT* point = (Win32.POINT*)data;
        PlatformPoint position = new PlatformPoint(point->X, point->Y);
        listener.OnMove(position);

        // WM_LBUTTONDOWN/UP, WM_RBUTTONDOWN/UP, WM_MBUTTONDOWN/UP
        if (message is 0x0201 or 0x0202 or 0x0204 or 0x0205 or 0x0207 or 0x0208)
        {
            bool swapped = Win32.GetSystemMetrics(SM_SWAPBUTTON) != 0;
            bool right = message is 0x0204 or 0x0205;
            GlobalMouseButton button = message is 0x0207 or 0x0208
                ? GlobalMouseButton.Middle
                : right != swapped ? GlobalMouseButton.Secondary : GlobalMouseButton.Primary;
            bool pressed = message is 0x0201 or 0x0204 or 0x0207;
            listener.OnButton(new GlobalMouseButtonEvent(button, pressed, position, Stopwatch.GetTimestamp()));
        }

        return false;
    }

    public void Dispose() => hook.Dispose();
}
