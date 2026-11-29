using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>Windows 低级键盘钩子。回调只写入队列，消息循环留在安装线程。</summary>
internal sealed partial class WindowsKeyHook : KeyEdgeSourceBase
{
    private const int WhKeyboardLl = 13;
    private const uint WmQuit = 0x0012;
    private static WindowsKeyHook? _current;
    private Thread? _thread;
    private uint _threadId;
    private nint _hook;
    private int _started;
    private int _stop;
    private int _disposed;
    private readonly ManualResetEventSlim _ready = new(false);

    public override void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "sayinput-win-hotkey",
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        Volatile.Write(ref _stop, 1);
        var threadId = Volatile.Read(ref _threadId);
        if (threadId != 0)
        {
            _ = Native.PostThreadMessageW(threadId, WmQuit, 0, 0);
        }
        _ready.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }
    public override bool? IsKeyDown(string canonicalKey)
    {
        var virtualKey = WindowsKeyMap.ToVirtualKey(canonicalKey);
        if (virtualKey is null)
        {
            return null;
        }

        if (IsPressed(virtualKey.Value))
        {
            return true;
        }

        if (canonicalKey is not ("left alt" or "left shift" or "left ctrl"))
        {
            return false;
        }

        var generic = canonicalKey switch
        {
            "left alt" => 0x12,
            "left shift" => 0x10,
            "left ctrl" => 0x11,
            _ => 0,
        };
        var opposite = canonicalKey switch
        {
            "left alt" => 0xA5,
            "left shift" => 0xA1,
            "left ctrl" => 0xA3,
            _ => 0,
        };
        return IsPressed(generic) && !IsPressed(opposite);
    }

    private static bool IsPressed(int virtualKey) => (Native.GetAsyncKeyState(virtualKey) & 0x8000) != 0;


    private unsafe void Run()
    {
        try
        {
            Volatile.Write(ref _threadId, Native.GetCurrentThreadId());
            if (Volatile.Read(ref _stop) == 1)
            {
                return;
            }

            _current = this;
            var callback = (nint)(delegate* unmanaged[Stdcall]<int, nuint, nint, nint>)&Hook;
            _hook = Native.SetWindowsHookExW(WhKeyboardLl, callback, 0, 0);
            if (_hook == 0)
            {
                _hook = Native.SetWindowsHookExW(WhKeyboardLl, callback, Native.GetModuleHandleW(0), 0);
            }

            if (_hook == 0)
            {
                Availability = HotkeyAvailability.Failed;
                UnavailableReason = "低级键盘钩子安装失败，错误码 " + Marshal.GetLastWin32Error();
                return;
            }

            Availability = HotkeyAvailability.Ready;
            _ready.Set();
            if (Volatile.Read(ref _stop) == 1)
            {
                return;
            }

            while (true)
            {
                var read = Native.GetMessageW(out var message, 0, 0, 0);
                if (read == 0)
                {
                    break;
                }

                if (read < 0)
                {
                    Availability = HotkeyAvailability.Failed;
                    UnavailableReason = "热键消息循环退出，错误码 " + Marshal.GetLastWin32Error();
                    break;
                }

                _ = Native.TranslateMessage(ref message);
                _ = Native.DispatchMessageW(ref message);
            }

        }
        catch (Exception error)
        {
            Availability = HotkeyAvailability.Failed;
            UnavailableReason = "低级键盘钩子异常：" + error.Message;
        }
        finally
        {
            if (_hook != 0)
            {
                _ = Native.UnhookWindowsHookEx(_hook);
                _hook = 0;
            }

            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }

            _ready.Set();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint Hook(int code, nuint wParam, nint lParam)
    {
        var current = _current;
        var swallow = false;
        if (current is not null && code >= 0 && lParam != 0)
        {
            var info = *(KeyboardHookStruct*)lParam;
            var name = info.VkCode is 0x10 or 0x11 or 0x12 ? null : WindowsKeyMap.ToCanonical(info.VkCode);
            if (name is not null)
            {
                var down = (info.Flags & 0x80) == 0;
                _ = current.Publish(new KeyEdge(name, down, DateTimeOffset.UtcNow));
            }


            swallow = info.VkCode switch
            {
                0x5B => current.SwallowLeftWindows,
                0x5C => current.SwallowRightWindows,
                _ => false,
            };
        }

        if (swallow)
        {
            return 1;
        }

        return Native.CallNextHookEx(0, code, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct Msg
    {
        [FieldOffset(0)] public nint Hwnd;
        [FieldOffset(8)] public uint Message;
        [FieldOffset(16)] public nuint WParam;
        [FieldOffset(24)] public nint LParam;
        [FieldOffset(32)] public uint Time;
        [FieldOffset(40)] public int X;
        [FieldOffset(44)] public int Y;
    }

    private static partial class Native
    {
        [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        internal static partial nint SetWindowsHookExW(int idHook, nint callback, nint module, uint threadId);

        [LibraryImport("user32.dll")]
        internal static partial int UnhookWindowsHookEx(nint hook);

        [LibraryImport("user32.dll")]
        internal static partial nint CallNextHookEx(nint hook, int code, nuint wParam, nint lParam);

        [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
        internal static partial int GetMessageW(out Msg message, nint window, uint min, uint max);

        [LibraryImport("user32.dll")]
        internal static partial int TranslateMessage(ref Msg message);

        [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
        internal static partial nint DispatchMessageW(ref Msg message);

        [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
        internal static partial int PostThreadMessageW(uint threadId, uint message, nuint wParam, nint lParam);

        [LibraryImport("kernel32.dll")]
        internal static partial uint GetCurrentThreadId();
        [LibraryImport("user32.dll")]
        internal static partial short GetAsyncKeyState(int virtualKey);

        [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
        internal static partial nint GetModuleHandleW(nint moduleName);
    }
}
