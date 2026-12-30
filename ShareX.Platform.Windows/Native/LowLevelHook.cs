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

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.Platform.Windows.Native;

/// <summary>
/// Runs a low-level keyboard or mouse hook on its own thread and message loop. Windows calls a low-level hook for every input event
/// on the whole desktop, so a busy UI thread must never be the thread that answers the hook.
/// </summary>
internal sealed partial class LowLevelHook : IDisposable
{
    public const int WH_KEYBOARD_LL = 13;
    public const int WH_MOUSE_LL = 14;

    /// <summary>Gets the hook message and event data on the hook thread. Returns true to stop the event from reaching other applications.</summary>
    public delegate bool InputCallback(uint message, IntPtr data);

    private delegate nint HookProc(int code, nuint message, nint data);

    private readonly int hookType;
    private readonly InputCallback onInput;
    private readonly HookProc callback; // The field keeps the delegate alive while Windows holds the native pointer.
    private readonly Thread thread;
    private uint threadId;
    private int disposed;

    public LowLevelHook(int hookType, InputCallback onInput, string threadName)
    {
        this.hookType = hookType;
        this.onInput = onInput;
        callback = OnHook;
        TaskCompletionSource initialized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        thread = new Thread(() => Run(initialized))
        {
            IsBackground = true,
            Name = threadName,
            Priority = ThreadPriority.AboveNormal
        };
        thread.Start();

        try
        {
            initialized.Task.GetAwaiter().GetResult();
        }
        catch
        {
            thread.Join();
            throw;
        }
    }

    private void Run(TaskCompletionSource initialized)
    {
        IntPtr hook = IntPtr.Zero;

        try
        {
            threadId = Win32.GetCurrentThreadId();
            // Create the message queue before reporting readiness, so Dispose can post WM_QUIT straight away.
            Win32.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            hook = SetWindowsHookEx(hookType, callback, GetModuleHandle(IntPtr.Zero), 0);

            if (hook == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            initialized.SetResult();

            while (Win32.GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
            {
            }
        }
        catch (Exception e)
        {
            initialized.TrySetException(e);
        }
        finally
        {
            if (hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hook);
            }
        }
    }

    private nint OnHook(int code, nuint message, nint data)
    {
        if (code >= 0)
        {
            try
            {
                if (onInput((uint)message, data))
                {
                    return 1;
                }
            }
            catch (Exception e)
            {
                // An exception must not cross the unmanaged boundary.
                Trace.TraceError("Low-level input hook failed: {0}", e);
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        // The hook is removed by its own thread.
        Win32.PostThreadMessage(threadId, Win32.WM_QUIT, 0, 0);

        if (Thread.CurrentThread != thread)
        {
            thread.Join();
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial IntPtr SetWindowsHookEx(int hookType, HookProc callback, IntPtr module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(IntPtr hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(IntPtr hook, int code, nuint message, nint data);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial IntPtr GetModuleHandle(IntPtr moduleName);
}
