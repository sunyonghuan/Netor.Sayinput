using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>macOS 会话级事件钩。只监听，不吞键。未授权时给出辅助功能提示。</summary>
internal sealed partial class MacKeyHook : KeyEdgeSourceBase
{
    private const uint Utf8 = 0x08000100;
    private const ulong EventMask = (1UL << 10) | (1UL << 11) | (1UL << 12);
    private static MacKeyHook? _current;
    private Thread? _thread;
    private nint _tap;
    private nint _source;
    private nint _mode;
    private nint _runLoop;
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
            Name = "sayinput-mac-hotkey",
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
        var loop = Volatile.Read(ref _runLoop);
        if (loop != 0)
        {
            Native.CFRunLoopStop(loop);
        }
        _ready.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }

    public override bool CanOpenPermissionSettings => true;

    public override bool? IsKeyDown(string canonicalKey)
    {
        var code = MacKeyMap.ToKeyCode(canonicalKey);
        if (code is null)
        {
            return null;
        }

        return Native.CGEventSourceKeyState(1, code.Value) != 0;
    }

    public override void OpenPermissionSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "open",
                ArgumentList = { "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility" },
                UseShellExecute = false,
            });
        }
        catch (Exception)
        {
        }
    }

    private unsafe void Run()
    {
        try
        {
            if (Volatile.Read(ref _stop) == 1)
            {
                return;
            }

            _current = this;
            var callback = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&Tap;
            _tap = Native.CGEventTapCreate(1, 0, 1, EventMask, callback, 0);
            if (_tap == 0)
            {
                Availability = HotkeyAvailability.PermissionDenied;
                UnavailableReason = "需要辅助功能权限才能监听全局热键";
                return;
            }

            _source = Native.CFMachPortCreateRunLoopSource(0, _tap, 0);
            _mode = Native.CFStringCreateWithCString(0, "kCFRunLoopDefaultMode", Utf8);
            var loop = Native.CFRunLoopGetCurrent();
            Volatile.Write(ref _runLoop, loop);
            Native.CFRunLoopAddSource(loop, _source, _mode);
            Native.CGEventTapEnable(_tap, 1);
            Availability = HotkeyAvailability.Ready;
            _ready.Set();
            if (Volatile.Read(ref _stop) == 1)
            {
                return;
            }

            Native.CFRunLoopRun();
        }
        catch (Exception error)
        {
            Availability = HotkeyAvailability.Failed;
            UnavailableReason = "macOS 热键异常：" + error.Message;
        }
        finally
        {
            if (_tap != 0)
            {
                Native.CGEventTapEnable(_tap, 0);
                Native.CFRelease(_tap);
                _tap = 0;
            }

            if (_source != 0)
            {
                Native.CFRelease(_source);
                _source = 0;
            }

            if (_mode != 0)
            {
                Native.CFRelease(_mode);
                _mode = 0;
            }

            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }

            _ready.Set();
        }
    }

    [UnmanagedCallersOnly]
    private static nint Tap(nint proxy, uint type, nint evt, nint userInfo)
    {
        _ = proxy;
        _ = userInfo;
        var current = _current;
        if (current is null || evt == 0)
        {
            return evt;
        }

        if (type is 0xFFFFFFFEu or 0xFFFFFFFFu)
        {
            if (current._tap != 0)
            {
                Native.CGEventTapEnable(current._tap, 1);
            }

            return evt;
        }

        var keycode = (ushort)Native.CGEventGetIntegerValueField(evt, 9);
        var name = MacKeyMap.ToCanonical(keycode);
        if (name is null)
        {
            return evt;
        }

        var down = type switch
        {
            10 => Native.CGEventGetIntegerValueField(evt, 8) == 0,
            11 => false,
            12 => MacKeyMap.IsDown(keycode, Native.CGEventGetFlags(evt)),
            _ => false,
        };
        if (type is 10 or 11 or 12)
        {
            _ = current.Publish(new KeyEdge(name, down, DateTimeOffset.UtcNow));
        }

        return evt;
    }

    private static partial class Native
    {
        [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        internal static partial nint CGEventTapCreate(int tap, int place, int options, ulong events, nint callback, nint userInfo);

        [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        internal static partial void CGEventTapEnable(nint tap, byte enable);
        [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        internal static partial byte CGEventSourceKeyState(int stateId, ushort keycode);


        [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        internal static partial long CGEventGetIntegerValueField(nint evt, int field);

        [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        internal static partial ulong CGEventGetFlags(nint evt);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial nint CFRunLoopGetCurrent();

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial void CFRunLoopAddSource(nint loop, nint source, nint mode);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial void CFRunLoopRun();

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial void CFRunLoopStop(nint loop);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial void CFRelease(nint value);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    }
}
