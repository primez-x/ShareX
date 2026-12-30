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

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ShareX.ScreenRecordingLib.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct SizeInt32
{
    public int Width;
    public int Height;
}

// These structs describe native COM/WinRT objects, not managed COM implementations. Use them only through
// pointers owned by ComPtr<T>. Slots include all inherited methods, including those we do not call.
[Guid("00000000-0000-0000-c000-000000000046")]
internal unsafe struct IUnknown
{
    public void** Vtable;
    public HRESULT QueryInterface(Guid* iid, void** result)
    {
        fixed (IUnknown* self = &this)
            return ((delegate* unmanaged[Stdcall]<IUnknown*, Guid*, void**, HRESULT>)Vtable[0])(self, iid, result);
    }
    public uint AddRef()
    {
        fixed (IUnknown* self = &this)
            return ((delegate* unmanaged[Stdcall]<IUnknown*, uint>)Vtable[1])(self);
    }
    public uint Release()
    {
        fixed (IUnknown* self = &this)
            return ((delegate* unmanaged[Stdcall]<IUnknown*, uint>)Vtable[2])(self);
    }
}

[Guid("30d5a829-7fa4-4026-83bb-d75bae4ea99e")]
internal unsafe struct IClosable
{
    public void** Vtable;
    public HRESULT Close()
    {
        fixed (IClosable* self = &this)
            return ((delegate* unmanaged[Stdcall]<IClosable*, HRESULT>)Vtable[6])(self);
    }
}

internal static unsafe class WinRtHelpers
{
    public static void CloseAndDispose<T>(ComPtr<T>? ptr) where T : unmanaged
    {
        if (ptr == null) return;
        try
        {
            if (ptr.Pointer != null)
            {
                Guid closableIid = typeof(IClosable).GUID;
                void* rawClosable;
                if (((IUnknown*)ptr.Pointer)->QueryInterface(&closableIid, &rawClosable).Succeeded && rawClosable != null)
                {
                    try { ((IClosable*)rawClosable)->Close(); }
                    finally { ((IUnknown*)rawClosable)->Release(); }
                }
            }
        }
        finally
        {
            ptr.Dispose();
        }
    }

    public static ComPtr<T> GetActivationFactory<T>(string runtimeClassName) where T : unmanaged
    {
        nint className;
        fixed (char* chars = runtimeClassName)
            NativeMethods.WindowsCreateString(chars, (uint)runtimeClassName.Length, &className).ThrowOnFailure();
        try
        {
            Guid iid = typeof(T).GUID;
            void* rawFactory;
            NativeMethods.RoGetActivationFactory(className, &iid, &rawFactory).ThrowOnFailure();
            return new ComPtr<T>((T*)rawFactory);
        }
        finally
        {
            NativeMethods.WindowsDeleteString(className);
        }
    }
}

[Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356")]
internal unsafe struct IGraphicsCaptureItemInterop
{
    public void** Vtable;
    public HRESULT CreateForWindow(nint window, Guid* iid, void** result)
    {
        fixed (IGraphicsCaptureItemInterop* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureItemInterop*, nint, Guid*, void**, HRESULT>)Vtable[3])(self, window, iid, result);
    }
    public HRESULT CreateForMonitor(nint monitor, Guid* iid, void** result)
    {
        fixed (IGraphicsCaptureItemInterop* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureItemInterop*, nint, Guid*, void**, HRESULT>)Vtable[4])(self, monitor, iid, result);
    }
}

[Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760")]
internal unsafe struct IGraphicsCaptureItem
{
    public void** Vtable;
    public HRESULT GetSize(SizeInt32* size)
    {
        fixed (IGraphicsCaptureItem* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureItem*, SizeInt32*, HRESULT>)Vtable[7])(self, size);
    }
    public HRESULT AddClosed(nint handler, long* token)
    {
        fixed (IGraphicsCaptureItem* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureItem*, nint, long*, HRESULT>)Vtable[8])(self, handler, token);
    }
    public HRESULT RemoveClosed(long token)
    {
        fixed (IGraphicsCaptureItem* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureItem*, long, HRESULT>)Vtable[9])(self, token);
    }
}

[Guid("2224a540-5974-49aa-b232-0882536f4cb5")]
internal unsafe struct IGraphicsCaptureSessionStatics
{
    public void** Vtable;
    public HRESULT IsSupported(byte* result)
    {
        fixed (IGraphicsCaptureSessionStatics* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureSessionStatics*, byte*, HRESULT>)Vtable[6])(self, result);
    }
}

[Guid("589b103f-6bbc-5df5-a991-02e28b3b66d5")]
internal unsafe struct IDirect3D11CaptureFramePoolStatics2
{
    public void** Vtable;
    public HRESULT CreateFreeThreaded(void* device, int pixelFormat, int numberOfBuffers, SizeInt32 size, void** result)
    {
        fixed (IDirect3D11CaptureFramePoolStatics2* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFramePoolStatics2*, void*, int, int, SizeInt32, void**, HRESULT>)Vtable[6])(
                self, device, pixelFormat, numberOfBuffers, size, result);
    }
}

[Guid("24eb6d22-1975-422e-82e7-780dbd8ddf24")]
internal unsafe struct IDirect3D11CaptureFramePool
{
    public void** Vtable;
    public HRESULT TryGetNextFrame(void** frame)
    {
        fixed (IDirect3D11CaptureFramePool* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFramePool*, void**, HRESULT>)Vtable[7])(self, frame);
    }
    public HRESULT CreateCaptureSession(IGraphicsCaptureItem* item, void** session)
    {
        fixed (IDirect3D11CaptureFramePool* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFramePool*, IGraphicsCaptureItem*, void**, HRESULT>)Vtable[10])(self, item, session);
    }
}

[Guid("fa50c623-38da-4b32-acf3-fa9734ad800e")]
internal unsafe struct IDirect3D11CaptureFrame
{
    public void** Vtable;
    public HRESULT GetSurface(void** surface)
    {
        fixed (IDirect3D11CaptureFrame* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFrame*, void**, HRESULT>)Vtable[6])(self, surface);
    }
    public HRESULT GetSystemRelativeTime(long* duration)
    {
        fixed (IDirect3D11CaptureFrame* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFrame*, long*, HRESULT>)Vtable[7])(self, duration);
    }
    public HRESULT GetContentSize(SizeInt32* size)
    {
        fixed (IDirect3D11CaptureFrame* self = &this)
            return ((delegate* unmanaged[Stdcall]<IDirect3D11CaptureFrame*, SizeInt32*, HRESULT>)Vtable[8])(self, size);
    }
}

[Guid("814e42a9-f70f-4ad7-939b-fddcc6eb880d")]
internal unsafe struct IGraphicsCaptureSession
{
    public void** Vtable;
    public HRESULT StartCapture()
    {
        fixed (IGraphicsCaptureSession* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureSession*, HRESULT>)Vtable[6])(self);
    }
}

[Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e")]
internal unsafe struct IGraphicsCaptureSession2
{
    public void** Vtable;
    public HRESULT PutIsCursorCaptureEnabled(byte value)
    {
        fixed (IGraphicsCaptureSession2* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureSession2*, byte, HRESULT>)Vtable[7])(self, value);
    }
}

[Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be")]
internal unsafe struct IGraphicsCaptureSession3
{
    public void** Vtable;
    public HRESULT PutIsBorderRequired(byte value)
    {
        fixed (IGraphicsCaptureSession3* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureSession3*, byte, HRESULT>)Vtable[7])(self, value);
    }
}

// Windows 11 24H2 adds capture pacing independently of the session's original interface.
// Declare it here so the library can retain its Windows 11 22H2 SDK/runtime baseline.
[Guid("67c0ea62-1f85-5061-925a-239be0ac09cb")]
internal unsafe struct IGraphicsCaptureSession5
{
    public void** Vtable;
    public HRESULT SetMinUpdateInterval(long duration)
    {
        fixed (IGraphicsCaptureSession5* self = &this)
            // IInspectable occupies slots 0-5; the getter is slot 6 and the setter is slot 7.
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureSession5*, long, HRESULT>)Vtable[7])(self, duration);
    }
}

[Guid("743ed370-06ec-5040-a58a-901f0f757095")]
internal unsafe struct IGraphicsCaptureAccessStatics
{
    public void** Vtable;
    public HRESULT RequestAccessAsync(int kind, void** operation)
    {
        fixed (IGraphicsCaptureAccessStatics* self = &this)
            return ((delegate* unmanaged[Stdcall]<IGraphicsCaptureAccessStatics*, int, void**, HRESULT>)Vtable[6])(self, kind, operation);
    }
}

[Guid("00000036-0000-0000-c000-000000000046")]
internal unsafe struct IAsyncInfo
{
    public void** Vtable;
    public HRESULT GetStatus(int* status)
    {
        fixed (IAsyncInfo* self = &this)
            return ((delegate* unmanaged[Stdcall]<IAsyncInfo*, int*, HRESULT>)Vtable[7])(self, status);
    }
    public HRESULT GetErrorCode(HRESULT* errorCode)
    {
        fixed (IAsyncInfo* self = &this)
            return ((delegate* unmanaged[Stdcall]<IAsyncInfo*, HRESULT*, HRESULT>)Vtable[8])(self, errorCode);
    }
}

// Parameterized IID for Windows.Foundation.IAsyncOperation<AppCapabilityAccessStatus>.
[Guid("827caf42-5fe6-5b5b-84ce-c44834134d3d")]
internal unsafe struct IAsyncOperationAppCapabilityAccessStatus
{
    public void** Vtable;
    public HRESULT GetResults(int* result)
    {
        fixed (IAsyncOperationAppCapabilityAccessStatus* self = &this)
            return ((delegate* unmanaged[Stdcall]<IAsyncOperationAppCapabilityAccessStatus*, int*, HRESULT>)Vtable[8])(self, result);
    }
}

// Parameterized IID for Windows.Foundation.TypedEventHandler<GraphicsCaptureItem, object>.
[ComVisible(true)]
[Guid("e9c610c0-a68c-5bd9-8021-8589346eeee2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[EditorBrowsable(EditorBrowsableState.Never)]
public interface INativeCaptureItemClosedHandler
{
    [PreserveSig] int Invoke(nint sender, nint args);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class NativeCaptureItemClosedHandler(Action closed) : INativeCaptureItemClosedHandler
{
    public int Invoke(nint sender, nint args)
    {
        try { closed(); return 0; }
        catch (Exception ex) { return Marshal.GetHRForException(ex); }
    }
}
