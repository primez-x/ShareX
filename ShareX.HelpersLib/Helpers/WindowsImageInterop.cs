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

using SkiaSharp;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ShareX.HelpersLib;

/// <summary>Windows capture and shell handles enter the image pipeline as Skia bitmaps.</summary>
public static class WindowsImageInterop
{
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW", SetLastError = true)]
    private static extern int GetBitmapObject(IntPtr handle, int size, out NativeBitmap bitmap);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr pixels,
        ref BITMAPINFOHEADER header, uint usage);
    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    public static Size GetBitmapSize(IntPtr bitmap)
    {
        if (GetBitmapObject(bitmap, Marshal.SizeOf<NativeBitmap>(), out NativeBitmap info) == 0)
            throw new Win32Exception();
        return new Size(info.Width, info.Height);
    }

    public static unsafe SKBitmap FromHBitmap(IntPtr handle, bool preserveAlpha = false)
    {
        Size size = GetBitmapSize(handle);
        SKBitmap result = new(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        IntPtr dc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            BITMAPINFOHEADER header = new(size.Width, -size.Height, 32) { biSize = 40, biSizeImage = checked((uint)size.Width * (uint)size.Height * 4) };
            if (GetDIBits(dc, handle, 0, (uint)size.Height, result.GetPixels(), ref header, 0) != size.Height)
                throw new Win32Exception();
            if (!preserveAlpha)
            {
                Span<uint> pixels = new((void*)result.GetPixels(), size.Width * size.Height);
                SetOpaque(pixels, pixels);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
        finally { NativeMethods.ReleaseDC(IntPtr.Zero, dc); }
    }

    public static SKBitmap Capture(Rectangle rectangle, Action<IntPtr> drawCursor = null, IntPtr window = default)
    {
        if (rectangle.Width <= 0 || rectangle.Height <= 0) return null;
        if (window == IntPtr.Zero) window = NativeMethods.GetDesktopWindow();
        IntPtr source = NativeMethods.GetWindowDC(window);
        if (source == IntPtr.Zero) throw new Win32Exception();
        try
        {
            // BitBlt writes every pixel, so the capture skips the background fill.
            return DrawNative(rectangle.Size, null, dc =>
            {
                if (!NativeMethods.BitBlt(dc, 0, 0, rectangle.Width, rectangle.Height, source,
                    rectangle.X, rectangle.Y, NativeRasterOperation.SourceCopy | NativeRasterOperation.CaptureBlt))
                    throw new Win32Exception();
                drawCursor?.Invoke(dc);
            });
        }
        finally { NativeMethods.ReleaseDC(window, source); }
    }

    private static unsafe SKBitmap DrawNative(Size size, SKColor? background, Action<IntPtr> draw, Action<SKCanvas> drawBackground = null)
    {
        IntPtr dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new Win32Exception();
        IntPtr handle = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            BITMAPINFOHEADER header = new(size.Width, -size.Height, 32) { biSize = 40, biSizeImage = checked((uint)size.Width * (uint)size.Height * 4) };
            handle = NativeMethods.CreateDIBSection(dc, ref header, 0, out IntPtr pixels, IntPtr.Zero, 0);
            if (handle == IntPtr.Zero) throw new Win32Exception();
            previous = NativeMethods.SelectObject(dc, handle);
            if (background != null || drawBackground != null)
            {
                using SKBitmap surface = new();
                if (!surface.InstallPixels(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul), pixels, size.Width * 4))
                    throw new InvalidOperationException("Unable to access Windows image pixels.");
                surface.Erase(background ?? SKColors.Black);
                if (drawBackground != null)
                {
                    using SKCanvas canvas = new(surface);
                    drawBackground(canvas);
                    canvas.Flush();
                }
            }
            draw(dc);
            GdiFlush();
            // GDI clears alpha. Copy the pixels out of the GDI bitmap and make every pixel opaque in the same pass.
            SKBitmap result = new(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            int count = size.Width * size.Height;
            SetOpaque(new ReadOnlySpan<uint>((void*)pixels, count), new Span<uint>((void*)result.GetPixels(), count));
            return result;
        }
        finally
        {
            if (previous != IntPtr.Zero) NativeMethods.SelectObject(dc, previous);
            if (handle != IntPtr.Zero) NativeMethods.DeleteObject(handle);
            NativeMethods.DeleteDC(dc);
        }
    }

    public static SKBitmap FromIcon(IntPtr icon, Size size = default, SKBitmap background = null, Point position = default)
    {
        if (icon == IntPtr.Zero) return null;
        if (size.IsEmpty && NativeMethods.GetIconInfo(icon, out IconInfo info))
        {
            try
            {
                Size maskSize = GetBitmapSize(info.hbmColor != IntPtr.Zero ? info.hbmColor : info.hbmMask);
                size = new Size(maskSize.Width, info.hbmColor != IntPtr.Zero ? maskSize.Height : maskSize.Height / 2);
            }
            finally
            {
                if (info.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmColor);
                if (info.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmMask);
            }
        }
        if (size.IsEmpty) return null;
        Action<IntPtr> draw = dc => NativeMethods.DrawIconEx(dc, 0, 0, icon, size.Width, size.Height, 0, IntPtr.Zero, NativeConstants.DI_NORMAL);
        using SKBitmap black = DrawNative(size, SKColors.Black, draw);
        using SKBitmap white = DrawNative(size, SKColors.White, draw);
        using SKBitmap composited = background == null ? null : DrawNative(size, SKColors.Black, draw,
            canvas => DrawBackgroundArea(canvas, background, new SKRectI(position.X, position.Y, position.X + size.Width, position.Y + size.Height)));
        SKBitmap result = SkiaImageHelpers.CreateBitmap(size.Width, size.Height);
        using SkiaPixelBuffer dark = new(black, true, PixelAccess.ReadOnly);
        using SkiaPixelBuffer light = new(white, true, PixelAccess.ReadOnly);
        using SkiaPixelBuffer output = new(result, true, PixelAccess.WriteOnly);
        for (int index = 0; index < output.PixelCount; index++)
        {
            ColorBgra d = dark.GetPixel(index), l = light.GetPixel(index);
            if (l.Red < d.Red || l.Green < d.Green || l.Blue < d.Blue)
            {
                // XOR cursor pixels depend on the destination and cannot be represented by alpha alone.
                SKColor color = composited?.GetPixel(index % size.Width, index / size.Width) ?? SKColors.Black;
                output.SetPixel(index, new ColorBgra(color.Blue, color.Green, color.Red));
                continue;
            }
            int alpha = 255 - Math.Clamp(Math.Max(l.Red - d.Red, Math.Max(l.Green - d.Green, l.Blue - d.Blue)), 0, 255);
            if (alpha == 0) continue;
            output.SetPixel(index, new ColorBgra((byte)Math.Min(255, d.Blue * 255 / alpha),
                (byte)Math.Min(255, d.Green * 255 / alpha), (byte)Math.Min(255, d.Red * 255 / alpha), (byte)alpha));
        }
        return result;
    }

    // Drawing a whole mutable bitmap makes Skia copy all of its pixels first, so share only the area under the cursor.
    private static void DrawBackgroundArea(SKCanvas canvas, SKBitmap background, SKRectI area)
    {
        SKRectI visible = SKRectI.Intersect(area, new SKRectI(0, 0, background.Width, background.Height));
        if (visible.IsEmpty) return;
        using SKBitmap subset = new();
        if (!background.ExtractSubset(subset, visible))
        {
            canvas.DrawBitmap(background, -area.Left, -area.Top);
            return;
        }
        canvas.DrawBitmap(subset, visible.Left - area.Left, visible.Top - area.Top);
    }

    public static System.Drawing.Icon ToIcon(this SKBitmap bitmap)
    {
        using System.IO.MemoryStream stream = new(bitmap.GetIconBytes(), false);
        using System.Drawing.Icon icon = new(stream);
        return (System.Drawing.Icon)icon.Clone();
    }

    /// <summary>Copies BGRA pixels and sets alpha to 255. The source and the target can be the same pixels.</summary>
    private static void SetOpaque(ReadOnlySpan<uint> source, Span<uint> target)
    {
        const uint Alpha = 0xFF000000;
        Vector<uint> alpha = new(Alpha);
        int index = 0;
        for (; index <= source.Length - Vector<uint>.Count; index += Vector<uint>.Count)
        {
            (new Vector<uint>(source[index..]) | alpha).CopyTo(target[index..]);
        }

        for (; index < source.Length; index++)
        {
            target[index] = source[index] | Alpha;
        }
    }
}
