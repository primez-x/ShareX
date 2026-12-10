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
/// Renders a frozen <see cref="SKBitmap"/> (and optional cursor overlay) directly onto Avalonia's Skia canvas
/// with zero intermediate WriteableBitmap allocation or pixel copy.
/// </summary>
internal sealed class FrozenScreenshotControl : Control
{
    private SKBitmap? _screenshot;
    private SKBitmap? _cursorBitmap;
    private DrawingPoint _cursorPosition;

    public void SetImage(SKBitmap screenshot, SKBitmap? cursorBitmap, DrawingPoint cursorPosition)
    {
        _screenshot = screenshot;
        _cursorBitmap = cursorBitmap;
        _cursorPosition = cursorPosition;
        Width = screenshot.Width;
        Height = screenshot.Height;
        InvalidateVisual();
    }

    public void Clear()
    {
        _screenshot = null;
        _cursorBitmap = null;
    }

    public override void Render(DrawingContext context)
    {
        SKBitmap? screenshot = _screenshot;
        if (screenshot == null)
        {
            return;
        }

        context.Custom(new DrawOperation(
            new Rect(0, 0, screenshot.Width, screenshot.Height),
            screenshot,
            _cursorBitmap,
            _cursorPosition));
    }

    public unsafe SKColor GetPixel(int x, int y)
    {
        SKBitmap? screenshot = _screenshot;
        if (screenshot == null)
        {
            return SKColors.Transparent;
        }

        int sx = Math.Clamp(x, 0, screenshot.Width - 1);
        int sy = Math.Clamp(y, 0, screenshot.Height - 1);
        SKColor baseColor = ReadBitmapPixelUnsafe(screenshot, sx, sy);

        SKBitmap? cursor = _cursorBitmap;
        if (cursor != null)
        {
            int cx = sx - _cursorPosition.X;
            int cy = sy - _cursorPosition.Y;
            if ((uint)cx < (uint)cursor.Width && (uint)cy < (uint)cursor.Height)
            {
                SKColor overlay = ReadBitmapPixelUnsafe(cursor, cx, cy);
                if (overlay.Alpha > 0)
                {
                    return BlendOver(baseColor, overlay);
                }
            }
        }

        return baseColor;
    }

    public unsafe bool CopyMagnifierPixels(ILockedFramebuffer framebuffer, int centerX, int centerY)
    {
        SKBitmap? screenshot = _screenshot;
        if (screenshot == null)
        {
            return false;
        }

        SKColorType colorType = screenshot.ColorType;
        if (colorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
        {
            return false;
        }

        IntPtr srcPixels = screenshot.GetPixels();
        if (srcPixels == IntPtr.Zero)
        {
            return false;
        }

        bool isBgra = colorType == SKColorType.Bgra8888;
        byte* srcBase = (byte*)srcPixels;
        int srcRowBytes = screenshot.RowBytes;
        int srcW = screenshot.Width;
        int srcH = screenshot.Height;

        int count = framebuffer.Size.Width;
        int radius = count / 2;
        byte* dstBase = (byte*)framebuffer.Address;
        int dstRowBytes = framebuffer.RowBytes;

        SKBitmap? cursor = _cursorBitmap;
        int cursorX0 = _cursorPosition.X;
        int cursorY0 = _cursorPosition.Y;
        int cursorW = cursor?.Width ?? 0;
        int cursorH = cursor?.Height ?? 0;
        bool cursorMightOverlap = cursor != null &&
            centerX + radius >= cursorX0 && centerX - radius < cursorX0 + cursorW &&
            centerY + radius >= cursorY0 && centerY - radius < cursorY0 + cursorH;

        for (int y = 0; y < count; y++)
        {
            int sy = Math.Clamp(centerY + y - radius, 0, srcH - 1);
            byte* srcRow = srcBase + sy * srcRowBytes;
            byte* dstRow = dstBase + y * dstRowBytes;

            for (int x = 0; x < count; x++)
            {
                int sx = Math.Clamp(centerX + x - radius, 0, srcW - 1);
                byte* sp = srcRow + sx * 4;
                byte b, g, r, a;
                if (isBgra)
                {
                    b = sp[0]; g = sp[1]; r = sp[2]; a = sp[3];
                }
                else
                {
                    r = sp[0]; g = sp[1]; b = sp[2]; a = sp[3];
                }

                if (cursorMightOverlap)
                {
                    int cx = sx - cursorX0;
                    int cy = sy - cursorY0;
                    if ((uint)cx < (uint)cursorW && (uint)cy < (uint)cursorH)
                    {
                        SKColor overlay = ReadBitmapPixelUnsafe(cursor!, cx, cy);
                        if (overlay.Alpha > 0)
                        {
                            SKColor blended = BlendOver(new SKColor(r, g, b, a), overlay);
                            r = blended.Red; g = blended.Green; b = blended.Blue; a = blended.Alpha;
                        }
                    }
                }

                int dOffset = x * 4;
                dstRow[dOffset] = b;
                dstRow[dOffset + 1] = g;
                dstRow[dOffset + 2] = r;
                dstRow[dOffset + 3] = a;
            }
        }

        return true;
    }

    public SKBitmap? Crop(DrawingRectangle bounds, bool screenshotIsOpaque)
    {
        SKBitmap? screenshot = _screenshot;
        if (screenshot == null || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        SKImageInfo info = new(
            bounds.Width,
            bounds.Height,
            SKColorType.Bgra8888,
            screenshotIsOpaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul,
            screenshot.ColorSpace);

        SKBitmap output = new(info);
        using SKCanvas canvas = new(output);
        canvas.DrawBitmap(
            screenshot,
            new SKRect(bounds.X, bounds.Y, bounds.Right, bounds.Bottom),
            new SKRect(0, 0, bounds.Width, bounds.Height));

        SKBitmap? cursor = _cursorBitmap;
        if (cursor != null)
        {
            DrawingRectangle cursorRect = new(_cursorPosition.X, _cursorPosition.Y, cursor.Width, cursor.Height);
            if (cursorRect.IntersectsWith(bounds))
            {
                canvas.DrawBitmap(cursor, _cursorPosition.X - bounds.X, _cursorPosition.Y - bounds.Y);
            }
        }

        canvas.Flush();
        return output;
    }

    private static unsafe SKColor ReadBitmapPixelUnsafe(SKBitmap bitmap, int x, int y)
    {
        IntPtr ptr = bitmap.GetPixels();
        if (ptr == IntPtr.Zero)
        {
            return bitmap.GetPixel(x, y);
        }

        byte* p = (byte*)ptr + y * bitmap.RowBytes + x * 4;
        return bitmap.ColorType switch
        {
            SKColorType.Bgra8888 => new SKColor(p[2], p[1], p[0], p[3]),
            SKColorType.Rgba8888 => new SKColor(p[0], p[1], p[2], p[3]),
            _ => bitmap.GetPixel(x, y)
        };
    }

    private static SKColor BlendOver(SKColor dst, SKColor src)
    {
        if (src.Alpha == 255) return src;
        int a = src.Alpha;
        int invA = 255 - a;
        byte r = (byte)((src.Red * a + dst.Red * invA + 127) / 255);
        byte g = (byte)((src.Green * a + dst.Green * invA + 127) / 255);
        byte b = (byte)((src.Blue * a + dst.Blue * invA + 127) / 255);
        return new SKColor(r, g, b, 255);
    }

    private sealed class DrawOperation(Rect bounds, SKBitmap screenshot, SKBitmap? cursorBitmap, DrawingPoint cursorPosition)
        : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            ISkiaSharpApiLeaseFeature? leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature == null)
            {
                return;
            }

            using ISkiaSharpApiLease lease = leaseFeature.Lease();
            SKCanvas canvas = lease.SkCanvas;
            canvas.DrawBitmap(screenshot, 0, 0);
            if (cursorBitmap != null)
            {
                canvas.DrawBitmap(cursorBitmap, cursorPosition.X, cursorPosition.Y);
            }
        }
    }
}
