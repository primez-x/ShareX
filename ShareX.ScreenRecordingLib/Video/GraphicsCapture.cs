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

using ShareX.ScreenRecordingLib.Native;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Box = Vortice.Mathematics.Box;

namespace ShareX.ScreenRecordingLib.Video;

internal sealed unsafe class GraphicsCapture : IDisposable
{
    private const int DirectXPixelFormatR16G16B16A16Float = 10;
    private const int DirectXPixelFormatB8G8R8A8UIntNormalized = 87;
    private const int GraphicsCaptureAccessKindBorderless = 0;
    private const int AppCapabilityAccessStatusAllowed = 4;

    internal sealed record Target(ComPtr<IGraphicsCaptureItem> Item, SizeInt32 Size, Rectangle Source, Point Destination, nint Monitor, nint WindowHandle = 0) : IDisposable
    {
        public void Dispose() => Item.Dispose();
    }

    private sealed class Source : IDisposable
    {
        public required Target Target;
        public required ComPtr<IDirect3D11CaptureFramePool> Pool;
        public required ComPtr<IGraphicsCaptureSession> Session;
        public required int InitialWidth;
        public required int InitialHeight;
        public required MonitorColorInfo Color;
        /// <summary>HDR sources only: the cropped FP16 frame the tone mapper reads.</summary>
        public ID3D11Texture2D? HdrFrame;
        public ID3D11ShaderResourceView? HdrFrameView;
        public NativeCaptureItemClosedHandler? ClosedHandler;
        public long ClosedToken;
        public bool HasClosedToken;
        public bool HasFrame;
        public int Closed;
        public void Dispose()
        {
            if (HasClosedToken)
            {
                Target.Item.Pointer->RemoveClosed(ClosedToken);
                HasClosedToken = false;
            }
            ClosedHandler = null;
            WinRtHelpers.CloseAndDispose(Session);
            WinRtHelpers.CloseAndDispose(Pool);
            HdrFrameView?.Dispose();
            HdrFrame?.Dispose();
            Target.Dispose();
        }
    }

    private readonly GraphicsDevice graphics;
    private readonly GpuVideoProcessor processor;
    private readonly bool cursor, borderless, hdrToneMapping;
    private readonly int fps;
    private readonly List<Source> sources = new();
    private HdrToneMapShader? toneMapper;
    public int Width { get; }
    public int Height { get; }
    public bool HasFrame => sources.All(x => x.HasFrame);
    public long LatestTimestamp { get; private set; }
    public bool HasEnded => sources.Any(x => Volatile.Read(ref x.Closed) != 0);

    private static bool IsCaptureSupported()
    {
        try
        {
            using ComPtr<IGraphicsCaptureSessionStatics> statics =
                WinRtHelpers.GetActivationFactory<IGraphicsCaptureSessionStatics>("Windows.Graphics.Capture.GraphicsCaptureSession");
            byte supported;
            return statics.Pointer->IsSupported(&supported).Succeeded && supported != 0;
        }
        catch
        {
            return false;
        }
    }

    public static List<Target> GetTargets(RecordingOptions options, out int width, out int height)
    {
        if (!IsCaptureSupported()) throw new NotSupportedException("Windows Graphics Capture is unavailable in this Windows session.");
        if (options.WindowHandle != 0)
        {
            if (!NativeMethods.IsWindow(options.WindowHandle)) throw new ArgumentException("The capture window no longer exists.");
            ComPtr<IGraphicsCaptureItem> item = CreateItem(options.WindowHandle, true, out SizeInt32 size);
            width = options.IsGif ? size.Width : size.Width & ~1;
            height = options.IsGif ? size.Height : size.Height & ~1;
            if (width < 2 || height < 2)
            {
                item.Dispose();
                throw new ArgumentException("The window has no capturable content.");
            }
            nint monitor = NativeMethods.MonitorFromWindow(options.WindowHandle, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
            return [new(item, size, new Rectangle(0, 0, width, height), Point.Empty, monitor, options.WindowHandle)];
        }

        width = options.IsGif ? options.Region.Width : options.Region.Width & ~1;
        height = options.IsGif ? options.Region.Height : options.Region.Height & ~1;
        if (width > 16384 || height > 16384) throw new ArgumentException("The capture region exceeds D3D11 texture limits.");
        Rectangle region = new(options.Region.Location, new Size(width, height));
        List<(nint Monitor, Rectangle Bounds)> monitors = new();
        GCHandle handle = GCHandle.Alloc(monitors);
        try
        {
            if (!NativeMethods.EnumDisplayMonitors(0, null, &CollectMonitor, GCHandle.ToIntPtr(handle)))
                throw new System.ComponentModel.Win32Exception();
        }
        finally { handle.Free(); }
        List<Target> targets = new();
        try
        {
            foreach ((nint monitor, Rectangle bounds) in monitors)
            {
                Rectangle intersection = Rectangle.Intersect(region, bounds);
                if (intersection.Width <= 0 || intersection.Height <= 0) continue;
                ComPtr<IGraphicsCaptureItem> item = CreateItem(monitor, false, out SizeInt32 size);
                targets.Add(new(item, size, new Rectangle(intersection.X - bounds.X, intersection.Y - bounds.Y, intersection.Width, intersection.Height),
                    new Point(intersection.X - region.X, intersection.Y - region.Y), monitor));
            }
        }
        catch
        {
            foreach (Target target in targets) target.Dispose();
            throw;
        }
        if (targets.Count == 0) throw new ArgumentException("The capture region does not intersect a display.");
        return targets;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL CollectMonitor(nint monitor, nint dc, RECT* bounds, nint state)
    {
        List<(nint Monitor, Rectangle Bounds)> monitors = (List<(nint, Rectangle)>)GCHandle.FromIntPtr(state).Target!;
        monitors.Add((monitor, Rectangle.FromLTRB(bounds->left, bounds->top, bounds->right, bounds->bottom)));
        return true;
    }

    private static ComPtr<IGraphicsCaptureItem> CreateItem(nint handle, bool window, out SizeInt32 size)
    {
        using ComPtr<IGraphicsCaptureItemInterop> factory =
            WinRtHelpers.GetActivationFactory<IGraphicsCaptureItemInterop>("Windows.Graphics.Capture.GraphicsCaptureItem");
        Guid itemIid = typeof(IGraphicsCaptureItem).GUID;
        void* rawItem;
        if (window) factory.Pointer->CreateForWindow(handle, &itemIid, &rawItem).ThrowOnFailure();
        else factory.Pointer->CreateForMonitor(handle, &itemIid, &rawItem).ThrowOnFailure();
        ComPtr<IGraphicsCaptureItem> item = new((IGraphicsCaptureItem*)rawItem);
        try
        {
            SizeInt32 itemSize;
            item.Pointer->GetSize(&itemSize).ThrowOnFailure();
            size = itemSize;
            return item;
        }
        catch
        {
            item.Dispose();
            throw;
        }
    }

    public GraphicsCapture(GraphicsDevice graphics, GpuVideoProcessor processor, List<Target> targets, bool cursor, int fps, bool hdrToneMapping)
    {
        this.graphics = graphics;
        this.processor = processor;
        this.cursor = cursor;
        this.fps = fps;
        this.hdrToneMapping = hdrToneMapping;
        Width = processor.Width;
        Height = processor.Height;
        try
        {
            borderless = RequestBorderlessAccess();
            CreateSources(targets);
        }
        catch { Dispose(); throw; }
    }

    private void CreateSources(List<Target> targets)
    {
        using ComPtr<IDirect3D11CaptureFramePoolStatics2> poolStatics =
            WinRtHelpers.GetActivationFactory<IDirect3D11CaptureFramePoolStatics2>("Windows.Graphics.Capture.Direct3D11CaptureFramePool");

        foreach (Target target in targets)
        {
            // On an HDR display, Windows' 8-bit conversion blows out HDR-aware apps, so capture FP16 and tone map.
            MonitorColorInfo color = hdrToneMapping ? MonitorColorInfo.Get(target.Monitor) : MonitorColorInfo.Sdr;
            void* rawPool;
            poolStatics.Pointer->CreateFreeThreaded(
                graphics.WinRTDevice.Pointer,
                color.IsHdr ? DirectXPixelFormatR16G16B16A16Float : DirectXPixelFormatB8G8R8A8UIntNormalized,
                2,
                target.Size,
                &rawPool).ThrowOnFailure();
            ComPtr<IDirect3D11CaptureFramePool> pool = new((IDirect3D11CaptureFramePool*)rawPool);

            ComPtr<IGraphicsCaptureSession> session;
            try
            {
                void* rawSession;
                pool.Pointer->CreateCaptureSession(target.Item.Pointer, &rawSession).ThrowOnFailure();
                session = new((IGraphicsCaptureSession*)rawSession);
            }
            catch
            {
                WinRtHelpers.CloseAndDispose(pool);
                throw;
            }

            Source source = new()
            {
                Target = target,
                Pool = pool,
                Session = session,
                InitialWidth = target.Size.Width,
                InitialHeight = target.Size.Height,
                Color = color
            };
            sources.Add(source);

            if (color.IsHdr)
            {
                toneMapper ??= new HdrToneMapShader(graphics);
                source.HdrFrame = graphics.CreateTexture(target.Source.Width, target.Source.Height, Format.R16G16B16A16_Float, BindFlags.ShaderResource);
                source.HdrFrameView = graphics.Device.CreateShaderResourceView(source.HdrFrame);
            }

            ConfigureCaptureInterval(session, fps);
            ConfigureSessionOptions(session, cursor, borderless);

            source.ClosedHandler = new NativeCaptureItemClosedHandler(() => Interlocked.Exchange(ref source.Closed, 1));
            nint handlerPtr = Marshal.GetComInterfaceForObject(source.ClosedHandler, typeof(INativeCaptureItemClosedHandler));
            try
            {
                long token;
                if (target.Item.Pointer->AddClosed(handlerPtr, &token).Succeeded)
                {
                    source.ClosedToken = token;
                    source.HasClosedToken = true;
                }
            }
            finally
            {
                Marshal.Release(handlerPtr);
            }
        }
    }

    private static void ConfigureSessionOptions(ComPtr<IGraphicsCaptureSession> session, bool cursorEnabled, bool borderlessEnabled)
    {
        Guid iid2 = typeof(IGraphicsCaptureSession2).GUID;
        void* rawSession2;
        if (((IUnknown*)session.Pointer)->QueryInterface(&iid2, &rawSession2).Succeeded && rawSession2 != null)
        {
            using ComPtr<IGraphicsCaptureSession2> session2 = new((IGraphicsCaptureSession2*)rawSession2);
            session2.Pointer->PutIsCursorCaptureEnabled(cursorEnabled ? (byte)1 : (byte)0).ThrowOnFailure();
        }

        if (borderlessEnabled)
        {
            Guid iid3 = typeof(IGraphicsCaptureSession3).GUID;
            void* rawSession3;
            if (((IUnknown*)session.Pointer)->QueryInterface(&iid3, &rawSession3).Succeeded && rawSession3 != null)
            {
                using ComPtr<IGraphicsCaptureSession3> session3 = new((IGraphicsCaptureSession3*)rawSession3);
                session3.Pointer->PutIsBorderRequired(0).ThrowOnFailure();
            }
        }
    }

    /// <summary>Called on the recording worker while media time is paused.</summary>
    public void Retarget(List<Target> targets)
    {
        DisposeSources();
        processor.Clear();
        LatestTimestamp = 0;
        try
        {
            CreateSources(targets);
            Start();
        }
        catch { DisposeSources(); throw; }
    }

    private static void ConfigureCaptureInterval(ComPtr<IGraphicsCaptureSession> session, int fps)
    {
        Guid iid = typeof(IGraphicsCaptureSession5).GUID;
        void* rawSession;
        HRESULT result = ((IUnknown*)session.Pointer)->QueryInterface(&iid, &rawSession);
        if (result.Value == unchecked((int)0x80004002)) return; // E_NOINTERFACE: older Windows uses its existing capture cadence.
        result.ThrowOnFailure();
        using ComPtr<IGraphicsCaptureSession5> extended = new((IGraphicsCaptureSession5*)rawSession);
        // Newer Windows can otherwise throttle WGC to 60 FPS even on a high-refresh display.
        extended.Pointer->SetMinUpdateInterval(TimeSpan.TicksPerSecond / fps).ThrowOnFailure();
    }

    private static bool RequestBorderlessAccess()
    {
        try
        {
            // Request access before creating sessions so Windows does not briefly show the border.
            // This constructor runs on the recorder's MTA worker, keeping consent off the UI thread.
            using ComPtr<IGraphicsCaptureAccessStatics> statics =
                WinRtHelpers.GetActivationFactory<IGraphicsCaptureAccessStatics>("Windows.Graphics.Capture.GraphicsCaptureAccess");
            void* rawOp;
            statics.Pointer->RequestAccessAsync(GraphicsCaptureAccessKindBorderless, &rawOp).ThrowOnFailure();
            using ComPtr<IAsyncOperationAppCapabilityAccessStatus> op = new((IAsyncOperationAppCapabilityAccessStatus*)rawOp);

            Guid infoIid = typeof(IAsyncInfo).GUID;
            void* rawInfo;
            ((IUnknown*)op.Pointer)->QueryInterface(&infoIid, &rawInfo).ThrowOnFailure();
            using ComPtr<IAsyncInfo> info = new((IAsyncInfo*)rawInfo);

            int status = 0;
            long deadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < deadline)
            {
                info.Pointer->GetStatus(&status).ThrowOnFailure();
                if (status != 0) break; // 0 = Started, 1 = Completed, 2 = Canceled, 3 = Error
                Thread.Sleep(1);
            }

            if (status != 1) return false;

            int accessStatus;
            op.Pointer->GetResults(&accessStatus).ThrowOnFailure();
            return accessStatus == AppCapabilityAccessStatusAllowed;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            // Borderless access is optional; preserve recording when a host or policy disallows it.
            System.Diagnostics.Debug.WriteLine($"Borderless screen capture is unavailable: {ex.Message}");
            return false;
        }
    }

    public void Start()
    {
        foreach (Source source in sources) source.Session.Pointer->StartCapture().ThrowOnFailure();
    }

    /// <summary>Only this worker uses the immediate context. Frame-pool surfaces are released after GPU copying.</summary>
    public void Update()
    {
        foreach (Source source in sources)
        {
            if (Volatile.Read(ref source.Closed) != 0) continue;
            // Closed is not always delivered before capture stops publishing frames. HWND validity
            // gives the worker a deterministic end condition even without a WinRT event dispatcher.
            if (source.Target.WindowHandle != 0 && !NativeMethods.IsWindow(source.Target.WindowHandle))
            {
                Interlocked.Exchange(ref source.Closed, 1);
                continue;
            }
            ComPtr<IDirect3D11CaptureFrame>? latest = null;
            try
            {
                // Bounded drain: the producer may continue publishing while this thread consumes.
                for (int i = 0; i < 2; i++)
                {
                    void* rawNext;
                    source.Pool.Pointer->TryGetNextFrame(&rawNext).ThrowOnFailure();
                    if (rawNext == null) break;
                    WinRtHelpers.CloseAndDispose(latest);
                    latest = new((IDirect3D11CaptureFrame*)rawNext);
                }
                if (latest == null) continue;
                SizeInt32 contentSize;
                latest.Pointer->GetContentSize(&contentSize).ThrowOnFailure();
                if (contentSize.Width != source.InitialWidth || contentSize.Height != source.InitialHeight)
                {
                    Interlocked.Exchange(ref source.Closed, 1);
                    continue;
                }
                Rectangle crop = source.Target.Source;
                int copyWidth = Math.Min(crop.Width, contentSize.Width - crop.X);
                int copyHeight = Math.Min(crop.Height, contentSize.Height - crop.Y);
                if (copyWidth <= 0 || copyHeight <= 0) continue;

                void* rawSurface;
                latest.Pointer->GetSurface(&rawSurface).ThrowOnFailure();
                using ComPtr<IUnknown> surface = new((IUnknown*)rawSurface);

                Guid iid = typeof(IDirect3DDxgiInterfaceAccess).GUID;
                void* rawAccess;
                surface.Pointer->QueryInterface(&iid, &rawAccess).ThrowOnFailure();
                using IDirect3DDxgiInterfaceAccess access = new((nint)rawAccess);
                using ID3D11Texture2D texture = access.GetInterface<ID3D11Texture2D>();
                // Clear padding outside the source (odd dimensions are cropped to even NV12 dimensions).
                if (sources.Count == 1 && source.Target.Source.Location == Point.Empty) processor.Clear();
                Box box = new(crop.X, crop.Y, 0, crop.X + copyWidth, crop.Y + copyHeight, 1);
                if (source.HdrFrame != null)
                {
                    // Frame-pool surfaces are not guaranteed to be shader readable, so copy the crop first.
                    graphics.Context.CopySubresourceRegion(source.HdrFrame, 0, 0, 0, 0, texture, 0, box);
                    toneMapper!.Draw(processor.CanvasView, source.HdrFrameView!,
                        new Rectangle(source.Target.Destination, new Size(copyWidth, copyHeight)), source.Color);
                }
                else
                {
                    graphics.Context.CopySubresourceRegion(processor.Canvas, 0,
                        (uint)source.Target.Destination.X, (uint)source.Target.Destination.Y, 0, texture, 0, box);
                }
                source.HasFrame = true;
                long relativeTime;
                latest.Pointer->GetSystemRelativeTime(&relativeTime).ThrowOnFailure();
                LatestTimestamp = Math.Max(LatestTimestamp, relativeTime);
            }
            finally { WinRtHelpers.CloseAndDispose(latest); }
        }
    }

    private void DisposeSources()
    {
        foreach (Source source in sources)
        {
            source.Dispose();
        }
        sources.Clear();
    }

    public void Dispose()
    {
        DisposeSources();
        toneMapper?.Dispose();
    }
}
