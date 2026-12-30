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
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using System;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ShareX.ScreenCaptureLib.Presentation.RegionCapture;

/// <summary>
/// Draws the frozen screenshot, and the captured cursor over it, straight from their bitmaps. Region capture uses this
/// control instead of the editor workspace when annotations are off, so no copy of the screenshot is made.
/// </summary>
internal sealed class FrozenScreenshotControl : Control
{
    private SKBitmap? _screenshot;
    private SKBitmap? _cursor;
    private DrawingPoint _cursorPosition;

    /// <summary>Shows the bitmaps, which the caller keeps and disposes after <see cref="Clear"/>.</summary>
    public void SetImage(SKBitmap screenshot, SKBitmap? cursor, DrawingPoint cursorPosition)
    {
        // Skia shares the pixels of an immutable bitmap with the images made from it. It copies a mutable bitmap.
        screenshot.SetImmutable();
        cursor?.SetImmutable();
        _screenshot = screenshot;
        _cursor = cursor;
        _cursorPosition = cursorPosition;
        Width = screenshot.Width;
        Height = screenshot.Height;
        InvalidateVisual();
    }

    public void Clear()
    {
        _screenshot = null;
        _cursor = null;
    }

    public override void Render(DrawingContext context)
    {
        if (_screenshot != null)
        {
            context.Custom(new DrawOperation(_screenshot, _cursor, _cursorPosition));
        }
    }

    public SKColor GetPixel(int x, int y)
    {
        if (_screenshot == null)
        {
            return SKColors.Transparent;
        }

        SKColor color = _screenshot.GetPixel(x, y);
        int cursorX = x - _cursorPosition.X;
        int cursorY = y - _cursorPosition.Y;

        return _cursor != null && cursorX >= 0 && cursorY >= 0 && cursorX < _cursor.Width && cursorY < _cursor.Height
            ? BlendOver(color, _cursor.GetPixel(cursorX, cursorY))
            : color;
    }

    /// <summary>Returns a new bitmap with the pixels inside <paramref name="bounds"/>, the cursor included.</summary>
    public SKBitmap? Crop(DrawingRectangle bounds, bool isOpaque)
    {
        if (_screenshot == null)
        {
            return null;
        }

        SKBitmap output = new(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Bgra8888,
            isOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul, _screenshot.ColorSpace));
        output.Erase(SKColors.Transparent);
        using SKCanvas canvas = new(output);
        canvas.DrawBitmap(_screenshot, -bounds.X, -bounds.Y, SKSamplingOptions.Default);

        if (_cursor != null)
        {
            canvas.DrawBitmap(_cursor, _cursorPosition.X - bounds.X, _cursorPosition.Y - bounds.Y, SKSamplingOptions.Default);
        }

        return output;
    }

    private static SKColor BlendOver(SKColor background, SKColor color)
    {
        int alpha = color.Alpha;
        byte Blend(byte below, byte above) => (byte)((above * alpha + below * (255 - alpha) + 127) / 255);
        return new SKColor(Blend(background.Red, color.Red), Blend(background.Green, color.Green), Blend(background.Blue, color.Blue),
            Blend(background.Alpha, 255));
    }

    /// <summary>
    /// The render thread can still draw a frame after the window closes and disposes its bitmaps, so the operation holds
    /// its own images, which keep the shared pixels alive.
    /// </summary>
    private sealed class DrawOperation(SKBitmap screenshot, SKBitmap? cursor, DrawingPoint cursorPosition) : ICustomDrawOperation
    {
        private readonly SKImage _screenshotImage = SKImage.FromBitmap(screenshot);
        private readonly SKImage? _cursorImage = cursor == null ? null : SKImage.FromBitmap(cursor);

        public Rect Bounds { get; } = new(0, 0, screenshot.Width, screenshot.Height);

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public bool HitTest(Point p) => Bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                return;
            }

            using ISkiaSharpApiLease lease = feature.Lease();
            lease.SkCanvas.DrawImage(_screenshotImage, 0, 0, SKSamplingOptions.Default);

            if (_cursorImage != null)
            {
                lease.SkCanvas.DrawImage(_cursorImage, cursorPosition.X, cursorPosition.Y, SKSamplingOptions.Default);
            }
        }

        public void Dispose()
        {
            _screenshotImage.Dispose();
            _cursorImage?.Dispose();
        }
    }
}
