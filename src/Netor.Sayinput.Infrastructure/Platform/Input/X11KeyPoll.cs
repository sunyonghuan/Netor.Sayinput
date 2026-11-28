using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>
/// X11 用键盘位图轮询，约 8ms 一次。不抓键，避免抢占其他程序。
/// XRecord 结构布局容易错，轮询落在按下到开录 50ms 的预算内。
/// </summary>
internal sealed partial class X11KeyPoll : KeyEdgeSourceBase
{
    private readonly byte[] _previous = new byte[32];
    private readonly byte[] _current = new byte[32];
    private readonly Dictionary<string, bool> _down = new(StringComparer.Ordinal);
    private readonly object _stateGate = new();
    private Thread? _thread;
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

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "sayinput-x11-keys",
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
        _ready.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }
    public override bool? IsKeyDown(string canonicalKey)
    {
        if (Availability != HotkeyAvailability.Ready)
        {
            return null;
        }

        lock (_stateGate)
        {
            return _down.TryGetValue(canonicalKey, out var down) ? down : null;
        }
    }


    private void Loop()
    {
        nint display = 0;
        try
        {
            display = Native.XOpenDisplay(0);
            if (display == 0)
            {
                Availability = HotkeyAvailability.Failed;
                UnavailableReason = "打不开 X11 显示，全局热键不可用。";
                return;
            }

            ReadMap(display, _previous);
            Availability = HotkeyAvailability.Ready;
            _ready.Set();
            while (Volatile.Read(ref _stop) == 0)
            {
                ReadMap(display, _current);
                Remember(display, _current);
                PublishChanges(display);
                Buffer.BlockCopy(_current, 0, _previous, 0, _current.Length);
                Thread.Sleep(8);
            }
        }
        catch (DllNotFoundException)
        {
            Availability = HotkeyAvailability.Unsupported;
            UnavailableReason = "缺少 libX11，全局热键不可用。";
        }
        catch (Exception error)
        {
            Availability = HotkeyAvailability.Failed;
            UnavailableReason = "X11 热键异常：" + error.Message;
        }
        finally
        {
            if (display != 0)
            {
                _ = Native.XCloseDisplay(display);
            }

            _ready.Set();
        }
    }

    private void Remember(nint display, byte[] map)
    {
        lock (_stateGate)
        {
            _down.Clear();
            for (var code = 8; code < 256; code++)
            {
                var keysym = Native.XkbKeycodeToKeysym(display, (byte)code, 0, 0);
                var name = X11KeyMap.ToCanonical(keysym);
                if (name is null)
                {
                    continue;
                }

                var down = IsDown(map, code);
                if (_down.TryGetValue(name, out var already))
                {
                    _down[name] = already || down;
                }
                else
                {
                    _down[name] = down;
                }
            }
        }
    }

    private void PublishChanges(nint display)
    {
        for (var code = 8; code < 256; code++)
        {
            var down = IsDown(_current, code);
            var was = IsDown(_previous, code);
            if (down == was)
            {
                continue;
            }

            var keysym = Native.XkbKeycodeToKeysym(display, (byte)code, 0, 0);
            var name = X11KeyMap.ToCanonical(keysym);
            if (name is null)
            {
                continue;
            }

            _ = Publish(new KeyEdge(name, down, DateTimeOffset.UtcNow));
        }
    }

    private unsafe void ReadMap(nint display, byte[] target)
    {
        fixed (byte* pointer = target)
        {
            _ = Native.XQueryKeymap(display, pointer);
        }
    }

    private static bool IsDown(byte[] map, int code) =>
        (map[code >> 3] & (1 << (code & 7))) != 0;

    private static partial class Native
    {
        [LibraryImport("libX11.so.6")]
        internal static partial nint XOpenDisplay(nint name);

        [LibraryImport("libX11.so.6")]
        internal static partial int XCloseDisplay(nint display);

        [LibraryImport("libX11.so.6")]
        internal static unsafe partial int XQueryKeymap(nint display, byte* keys);

        [LibraryImport("libX11.so.6")]
        internal static partial ulong XkbKeycodeToKeysym(nint display, byte keycode, int group, int level);
    }
}
