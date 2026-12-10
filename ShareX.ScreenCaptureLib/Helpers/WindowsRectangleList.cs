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

using ShareX.HelpersLib;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;

namespace ShareX.ScreenCaptureLib
{
    public class WindowsRectangleList
    {
        /// <summary>
        /// Windows that detection skips. A skipped window does not hide the controls of the windows below. To add a window
        /// while <see cref="GetWindowInfoList"/> runs on another thread, lock the list.
        /// </summary>
        public List<IntPtr> IgnoreHandleList { get; set; } = new List<IntPtr>();
        public List<string> IgnoreClassNameList { get; set; } = new List<string>()
        {
            "CEF-OSC-WIDGET" // NVIDIA GeForce Overlay DT
        };
        public bool IncludeChildWindows { get; set; }
        public int Timeout { get; set; }

        private List<SimpleWindowInfo> windows;
        private HashSet<IntPtr> parentHandles;
        private HashSet<IntPtr> ignoreHandlesSnapshot;
        private int ignoreHandleCountSnapshot;
        private CancellationTokenSource cts;

        public List<SimpleWindowInfo> GetWindowInfoList()
        {
            windows = new List<SimpleWindowInfo>();
            parentHandles = new HashSet<IntPtr>();
            ignoreHandlesSnapshot = new HashSet<IntPtr>();
            ignoreHandleCountSnapshot = 0;
            RefreshIgnoreSnapshot();

            try
            {
                if (Timeout > 0)
                {
                    cts = new CancellationTokenSource();
                    cts.CancelAfter(Timeout);
                }

                bool EvalWindow(IntPtr hWnd, IntPtr _)
                {
                    return CheckHandle(hWnd, null);
                }

                NativeMethods.EnumWindows(EvalWindow, IntPtr.Zero);
            }
            catch
            {
            }
            finally
            {
                cts?.Dispose();
            }

            List<SimpleWindowInfo> result = new List<SimpleWindowInfo>();

            foreach (SimpleWindowInfo window in windows)
            {
                bool rectVisible = true;

                if (!window.IsWindow)
                {
                    // Only a window above hides a control. A sibling control or the client area of the same window does
                    // not: the Chromium D3D surface contains the page area of the browser.
                    foreach (SimpleWindowInfo window2 in result)
                    {
                        if (window2.IsWindow && window2.Rectangle.Contains(window.Rectangle))
                        {
                            rectVisible = false;
                            break;
                        }
                    }
                }

                if (rectVisible)
                {
                    result.Add(window);
                }
            }

            return result;
        }

        private void RefreshIgnoreSnapshot()
        {
            // IgnoreHandleList can grow while enumeration runs as additional monitor overlays open.
            // Only acquire the lock when the count changes (typically 0-3 times instead of thousands).
            int currentCount = IgnoreHandleList.Count;
            if (currentCount != ignoreHandleCountSnapshot)
            {
                lock (IgnoreHandleList)
                {
                    ignoreHandlesSnapshot.Clear();
                    foreach (IntPtr h in IgnoreHandleList)
                    {
                        ignoreHandlesSnapshot.Add(h);
                    }
                    ignoreHandleCountSnapshot = IgnoreHandleList.Count;
                }
            }
        }

        private bool CheckHandle(IntPtr handle, Rectangle? clipRect)
        {
            if (cts != null && cts.IsCancellationRequested)
            {
                return false;
            }

            RefreshIgnoreSnapshot();
            if (ignoreHandlesSnapshot.Contains(handle))
            {
                return true;
            }

            WindowInfo windowInfo = new WindowInfo(handle);

            if (!windowInfo.IsVisible)
            {
                return true;
            }

            bool isWindow = clipRect == null;

            if (isWindow)
            {
                if (windowInfo.IsCloaked)
                {
                    return true;
                }

                string className = windowInfo.ClassName;

                if (!string.IsNullOrEmpty(className) &&
                    IgnoreClassNameList.Any(ignore => className.Equals(ignore, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                WindowStyles exStyle = windowInfo.ExStyle;

                // Skip non-activatable tool windows (tiling manager overlays, system
                // auxiliaries, etc.). These are never the "real" application the user
                // intends to capture, and including them causes screenshot metadata
                // (filename, window title) to reflect the overlay instead of the app
                // underneath.
                if (exStyle.HasFlag(WindowStyles.WS_EX_TOOLWINDOW, WindowStyles.WS_EX_NOACTIVATE))
                {
                    return true;
                }
            }

            SimpleWindowInfo simpleWindowInfo = new SimpleWindowInfo(handle);

            if (isWindow)
            {
                simpleWindowInfo.IsWindow = true;
                simpleWindowInfo.Rectangle = CaptureHelpers.GetWindowRectangle(handle);
            }
            else
            {
                Rectangle rect = NativeMethods.GetWindowRect(handle);
                simpleWindowInfo.Rectangle = Rectangle.Intersect(rect, clipRect.Value);
            }

            if (!simpleWindowInfo.Rectangle.IsValid())
            {
                return true;
            }

            if (IncludeChildWindows && !parentHandles.Contains(handle))
            {
                parentHandles.Add(handle);

                bool EvalControl(IntPtr hWnd, IntPtr _)
                {
                    return CheckHandle(hWnd, simpleWindowInfo.Rectangle);
                }

                NativeMethods.EnumChildWindows(handle, EvalControl, IntPtr.Zero);
            }

            if (isWindow)
            {
                Rectangle clientRect = NativeMethods.GetClientRect(handle);

                if (clientRect.IsValid() && !IsSameAsWindowRectangle(clientRect, simpleWindowInfo.Rectangle))
                {
                    windows.Add(new SimpleWindowInfo(handle, clientRect));
                }
            }

            windows.Add(simpleWindowInfo);

            return true;
        }

        /// <summary>
        /// Whether a client area covers its window except for a thin border, as in windows that draw their own title bar.
        /// Such a client area isn't offered separately, otherwise it would always be picked instead of the whole window.
        /// </summary>
        private static bool IsSameAsWindowRectangle(Rectangle clientRect, Rectangle windowRect)
        {
            // Covers the 1 px window border up to 400% scaling, but stays well below the height of a real title bar.
            const int tolerance = 8;

            Rectangle visibleClientRect = Rectangle.Intersect(clientRect, windowRect);

            return !visibleClientRect.IsEmpty &&
                visibleClientRect.Left - windowRect.Left <= tolerance &&
                visibleClientRect.Top - windowRect.Top <= tolerance &&
                windowRect.Right - visibleClientRect.Right <= tolerance &&
                windowRect.Bottom - visibleClientRect.Bottom <= tolerance;
        }
    }
}