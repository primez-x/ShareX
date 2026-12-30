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
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.Platform.Windows;

/// <summary>RegisterHotKey on a dedicated message loop thread, so it works without a WinForms or Avalonia window.</summary>
public sealed class WindowsHotkeyService : IHotkeyService
{
    private const int UnassignedKey = 0xE8;

    private readonly object syncLock = new object();
    private readonly Queue<Command> commands = new Queue<Command>();
    private readonly Dictionary<int, PlatformHotkey> registrations = new Dictionary<int, PlatformHotkey>();
    private readonly Thread thread;
    private readonly TaskCompletionSource<uint> threadId = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool running = true;

    // Windows keeps some Win shortcuts for itself, for example Win+Shift+S for Snipping Tool, so RegisterHotKey fails for them.
    // A low-level keyboard hook sees the keys before Windows does, so ShareX takes these shortcuts with the hook instead.
    private readonly WindowsInputService input = new WindowsInputService();
    private LowLevelHook? keyboardHook;
    private HookedHotkey[] hookedHotkeys = []; // Replaced on the message loop thread, read on the hook thread.
    private HookedHotkey? blockedHotkey; // Used only on the hook thread while the hook runs.

    public WindowsHotkeyService()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "ShareX hotkeys" };
        thread.Start();
        threadId.Task.GetAwaiter().GetResult();
    }

    public FeatureSupport Support => running ? FeatureSupport.Supported : FeatureSupport.NotSupported("Global hotkeys are no longer available in this session.");

    public event EventHandler<HotkeyPressedEventArgs>? HotkeyPressed;

    public HotkeyRegistrationStatus Register(int id, PlatformHotkey hotkey)
    {
        if (!hotkey.IsValid || hotkey.KeyCode > 0xFF || hotkey.KeyCode is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5 ||
            (hotkey.Modifiers & ~(HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Super)) != 0)
        {
            return HotkeyRegistrationStatus.UnsupportedKey;
        }

        return Invoke(() =>
        {
            if (registrations.ContainsKey(id))
            {
                if (!ReleaseHotkey(id))
                {
                    return HotkeyRegistrationStatus.Failed;
                }

                registrations.Remove(id);
            }

            // ShareX's configurable repeat limit belongs to the shared caller. Keep native repeat events,
            // including when the user sets that limit to zero, just as WindowsHotkeyHost did in v22.
            if (Win32.RegisterHotKey(IntPtr.Zero, id, (uint)hotkey.Modifiers, (uint)hotkey.KeyCode))
            {
                registrations[id] = hotkey;
                return HotkeyRegistrationStatus.Registered;
            }

            if (Marshal.GetLastPInvokeError() != Win32.ERROR_HOTKEY_ALREADY_REGISTERED)
            {
                return HotkeyRegistrationStatus.Failed;
            }

            if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Super) && HookHotkey(id, hotkey))
            {
                registrations[id] = hotkey;
                return HotkeyRegistrationStatus.Registered;
            }

            return HotkeyRegistrationStatus.InUse;
        }, HotkeyRegistrationStatus.Failed);
    }

    public bool Unregister(int id) => Invoke(() =>
    {
        if (registrations.ContainsKey(id) && ReleaseHotkey(id))
        {
            registrations.Remove(id);
            return true;
        }

        return false;
    }, false);

    public void UnregisterAll()
    {
        Invoke(() =>
        {
            ReleaseAllHotkeys();
            return true;
        }, false);
    }

    private void ReleaseAllHotkeys()
    {
        foreach (int id in registrations.Keys)
        {
            ReleaseHotkey(id);
        }

        registrations.Clear();
    }

    private bool ReleaseHotkey(int id)
    {
        if (!hookedHotkeys.Any(x => x.Id == id))
        {
            return Win32.UnregisterHotKey(IntPtr.Zero, id);
        }

        Volatile.Write(ref hookedHotkeys, hookedHotkeys.Where(x => x.Id != id).ToArray());

        if (hookedHotkeys.Length == 0)
        {
            keyboardHook?.Dispose(); // Waits for the hook thread, which never waits for this thread.
            keyboardHook = null;
            blockedHotkey = null;
        }

        return true;
    }

    private bool HookHotkey(int id, PlatformHotkey hotkey)
    {
        // ShareX itself holds the keys already, so Windows does not reserve them.
        if (registrations.ContainsValue(hotkey))
        {
            return false;
        }

        try
        {
            keyboardHook ??= new LowLevelHook(LowLevelHook.WH_KEYBOARD_LL, OnKeyboardInput, "ShareX keyboard hook");
        }
        catch (Win32Exception exception)
        {
            Trace.TraceError("Unable to start the keyboard hook for hotkeys that Windows reserves: {0}", exception);
            return false;
        }

        Volatile.Write(ref hookedHotkeys, [.. hookedHotkeys, new HookedHotkey(id, hotkey)]);
        return true;
    }

    /// <summary>Runs on the hook thread for every key event on the desktop, so the work stays small and never waits for another thread.</summary>
    private bool OnKeyboardInput(uint message, IntPtr data)
    {
        bool keyDown = message is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;

        if (!keyDown && blockedHotkey == null)
        {
            return false;
        }

        int key = Marshal.ReadInt32(data); // vkCode is the first field of KBDLLHOOKSTRUCT.

        if (blockedHotkey?.Hotkey.KeyCode == key)
        {
            // Hide the repeats and the release of the key that started the hotkey, so Windows does not see half of the shortcut.
            // A new press after the modifiers changed is a normal key press, for example when the release went to the lock screen.
            if (!keyDown)
            {
                blockedHotkey = null;
                return true;
            }

            if (blockedHotkey.Hotkey.Modifiers == GetPressedModifiers())
            {
                return true;
            }

            blockedHotkey = null;
        }

        if (!keyDown)
        {
            return false;
        }

        HotkeyModifiers? modifiers = null;

        foreach (HookedHotkey hooked in Volatile.Read(ref hookedHotkeys))
        {
            // Read the modifiers only for a key that a hotkey uses.
            if (hooked.Hotkey.KeyCode == key && hooked.Hotkey.Modifiers == (modifiers ??= GetPressedModifiers()))
            {
                blockedHotkey = hooked;
                // Windows opens Start when Win goes up with no other key pressed since Win went down. A press of an unassigned key prevents that.
                input.SendKeyPress(UnassignedKey);
                // The same message RegisterHotKey sends, so the message loop handles both kinds of hotkey.
                Win32.PostThreadMessage(threadId.Task.Result, Win32.WM_HOTKEY, (nuint)hooked.Id, (nint)(((uint)key << 16) | (uint)hooked.Hotkey.Modifiers));
                return true;
            }
        }

        return false;
    }

    private static HotkeyModifiers GetPressedModifiers()
    {
        static bool IsDown(int virtualKey) => (Win32.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

        HotkeyModifiers modifiers = HotkeyModifiers.None;
        if (IsDown(0x12)) modifiers |= HotkeyModifiers.Alt; // VK_MENU
        if (IsDown(0x11)) modifiers |= HotkeyModifiers.Control; // VK_CONTROL
        if (IsDown(0x10)) modifiers |= HotkeyModifiers.Shift; // VK_SHIFT
        if (IsDown(0x5B) || IsDown(0x5C)) modifiers |= HotkeyModifiers.Super; // VK_LWIN, VK_RWIN
        return modifiers;
    }

    /// <summary>Hotkeys belong to the thread that registers them, so every call runs on the message loop thread.</summary>
    private T Invoke<T>(Func<T> action, T fallback)
    {
        if (!running)
        {
            return fallback;
        }

        if (Thread.CurrentThread == thread)
        {
            return action();
        }

        Command<T> command = new Command<T>(action, fallback);

        lock (syncLock)
        {
            if (!running)
            {
                return fallback;
            }

            commands.Enqueue(command);

            if (!Win32.PostThreadMessage(threadId.Task.Result, Win32.WM_APP, 0, 0))
            {
                command.Cancel();
            }
        }

        if (!command.Completion.Task.Wait(TimeSpan.FromSeconds(5)))
        {
            // Cancel only work that has not started. Never report failure and register the key later.
            command.Cancel();
        }

        return command.Completion.Task.GetAwaiter().GetResult();
    }

    private void Run()
    {
        try
        {
            // Create the message queue before anyone posts to it.
            Win32.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            threadId.TrySetResult(Win32.GetCurrentThreadId());

            while (running && Win32.GetMessage(out Win32.MSG message, IntPtr.Zero, 0, 0) > 0)
            {
                if (message.message == Win32.WM_HOTKEY)
                {
                    int id = (int)message.wParam;
                    uint data = unchecked((uint)message.lParam);

                    if (registrations.TryGetValue(id, out PlatformHotkey hotkey) && hotkey.KeyCode == (int)(data >> 16) &&
                        (uint)hotkey.Modifiers == (data & 0xFFFF))
                    {
                        RaiseHotkeyPressed(new HotkeyPressedEventArgs(id, hotkey));
                    }
                }
                else if (message.message == Win32.WM_APP)
                {
                    while (running)
                    {
                        Command command;

                        lock (syncLock)
                        {
                            if (!running || commands.Count == 0) break;
                            command = commands.Dequeue();
                        }

                        command.Execute();
                    }
                }
            }
        }
        catch (Exception exception)
        {
            threadId.TrySetException(exception);
            Trace.TraceError("Windows hotkey message loop failed: {0}", exception);
        }
        finally
        {
            StopAcceptingCommands();

            ReleaseAllHotkeys();
        }
    }

    private void RaiseHotkeyPressed(HotkeyPressedEventArgs args)
    {
        if (HotkeyPressed is not EventHandler<HotkeyPressedEventArgs> handlers) return;

        foreach (EventHandler<HotkeyPressedEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception exception)
            {
                // A subscriber must not kill the native thread and leave its callers waiting.
                Trace.TraceError("Windows hotkey handler failed: {0}", exception);
            }
        }
    }

    private void StopAcceptingCommands()
    {
        lock (syncLock)
        {
            running = false;

            while (commands.TryDequeue(out Command? command))
            {
                command.Cancel();
            }
        }
    }

    public void Dispose()
    {
        StopAcceptingCommands();
        if (threadId.Task.IsCompletedSuccessfully)
        {
            Win32.PostThreadMessage(threadId.Task.Result, Win32.WM_QUIT, 0, 0);
        }

        if (Thread.CurrentThread != thread)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private sealed record HookedHotkey(int Id, PlatformHotkey Hotkey);

    private abstract class Command
    {
        public abstract void Execute();
        public abstract void Cancel();
    }

    private sealed class Command<T>(Func<T> action, T fallback) : Command
    {
        private int started;
        public TaskCompletionSource<T> Completion { get; } = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Execute()
        {
            if (Interlocked.CompareExchange(ref started, 1, 0) != 0) return;

            try
            {
                Completion.TrySetResult(action());
            }
            catch (Exception exception)
            {
                Completion.TrySetException(exception);
            }
        }

        public override void Cancel()
        {
            if (Interlocked.CompareExchange(ref started, 1, 0) == 0)
            {
                Completion.TrySetResult(fallback);
            }
        }
    }
}
