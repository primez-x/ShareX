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
using ShareX.Platform;
using ShareX.ScreenCaptureLib;
using ShareX.ScreenCaptureLib.Presentation.RegionCapture;
using SkiaSharp;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using Bitmap = SkiaSharp.SKBitmap;

namespace ShareX
{
    public class CaptureRegion : CaptureBase
    {
        // Lets the region capture window disappear and the window's title bar finish fading to its active color, which
        // Windows starts when the region capture window closes. Shorter waits failed on Windows 11 because the two white
        // background captures differed.
        private const int TransparentCaptureDelay = 300;

        protected override async Task<TaskMetadata> ExecuteAsync(TaskSettings taskSettings)
        {
            return await ExecuteRegionCaptureAvaloniaAsync(taskSettings);
        }

        protected async Task<TaskMetadata> ExecuteRegionCaptureAvaloniaAsync(TaskSettings taskSettings)
        {
            long startTimestamp = Stopwatch.GetTimestamp();
            Screenshot screenshot = TaskHelpers.GetScreenshot(taskSettings);
            screenshot.CaptureCursor = false;

            bool windowPerMonitor = RegionCaptureTasks.UsesWindowPerMonitor(taskSettings.CaptureSettings.RegionCaptureOptions);
            Rectangle screenBounds = windowPerMonitor
                ? CaptureHelpers.GetActiveScreenBounds()
                : CaptureHelpers.GetScreenBounds();

            // Sample the cursor first: taking the screenshot can take a moment (screencapture on macOS), and by then the user may
            // already be dragging, which would put the cursor at the start of the selection instead of where it was.
            CursorCapture cursor = taskSettings.CaptureSettings.ShowCursor ? PlatformServices.Current.ScreenCapture.CaptureCursor() : null;

            SKBitmap frozenScreenshot = windowPerMonitor
                ? await screenshot.CaptureRectangleAsync(screenBounds)
                : await screenshot.CaptureFullscreenAsync();

            if (frozenScreenshot == null)
            {
                return null;
            }

            if (screenBounds.IsEmpty)
            {
                // GNOME and KDE on Wayland do not reveal the screen layout; the capture covers the whole desktop.
                screenBounds = new Rectangle(0, 0, frozenScreenshot.Width, frozenScreenshot.Height);
            }

            SKBitmap cursorBitmap = null;
            Point cursorPosition = Point.Empty;

            // The selection window draws the cursor over the screenshot. Wayland does not reveal the cursor.
            if (cursor != null)
            {
                cursorBitmap = PlatformImageConverter.ToSKBitmap(cursor.Image);
                // Screen coordinates to screenshot pixels: on a Retina Mac the screen is in points and the screenshot has two pixels each.
                double pixelsPerX = screenBounds.Width > 0 ? frozenScreenshot.Width / (double)screenBounds.Width : 1;
                double pixelsPerY = screenBounds.Height > 0 ? frozenScreenshot.Height / (double)screenBounds.Height : 1;
                cursorPosition = new Point((int)System.Math.Round((cursor.Position.X - screenBounds.X) * pixelsPerX),
                    (int)System.Math.Round((cursor.Position.Y - screenBounds.Y) * pixelsPerY));
            }

            AvaloniaRegionCaptureRequest request = new AvaloniaRegionCaptureRequest
            {
                Screenshot = frozenScreenshot,
                // Screen captures are opaque: Screenshot sets the alpha of every screen capture to 255.
                ScreenshotIsOpaque = true,
                ScreenBounds = screenBounds,
                RegionCaptureOptions = taskSettings.CaptureSettingsReference.RegionCaptureOptions,
                ImageEditorOptions = taskSettings.ToolsSettingsReference.ImageEditorOptions,
                // The editor is the only place to annotate; the selection window only selects.
                EnableAnnotations = false,
                AllowMultipleRegions = true,
                CursorBitmap = cursorBitmap,
                CursorPosition = cursorPosition,
                CaptureMonitor = windowPerMonitor ? screenshot.CaptureRectangle : null,
                StartTimestamp = startTimestamp
            };

            AvaloniaRegionCaptureResult result = await RegionCaptureIntegration.CaptureAsync(request);
            if (result == null)
            {
                return null;
            }

            Bitmap output = null;

            if (result.WindowHandle != 0 && taskSettings.CaptureSettings.CaptureTransparent)
            {
                output = await CaptureWindowTransparentAsync(taskSettings, result);
            }

            if (output != null)
            {
                result.Image.Dispose();
            }
            else
            {
                output = result.Image;
            }

            TaskMetadata metadata = new TaskMetadata(output);

            if (result.Window != null)
            {
                metadata.UpdateInfo(result.Window);
            }

            return metadata;
        }

        /// <summary>
        /// When a detected window was captured whole, gives it the rounded corners and, with "Capture window with
        /// shadow", the shadow that window capture has with "Capture window with transparency". The pixels inside the
        /// window still come from the region capture. Returns null if that isn't possible.
        /// </summary>
        private static async Task<Bitmap> CaptureWindowTransparentAsync(TaskSettings taskSettings, AvaloniaRegionCaptureResult result)
        {
            await Task.Delay(TransparentCaptureDelay);

            try
            {
                Screenshot screenshot = TaskHelpers.GetScreenshot(taskSettings);
                screenshot.CaptureCursor = false;
                return screenshot.CaptureWindowTransparent((IntPtr)result.WindowHandle, result.Image, result.ScreenRectangle);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e, "Transparent window capture failed.");
                return null;
            }
        }
    }
}
