using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>
/// X11 的 XTest 合成按键。只处理「按一下」「按住/抬起」两种动作，
/// 打开与关闭显示连接由调用方按需要包裹：一次注入内多次按键应复用同一个显示连接，
/// 每次按键都 XOpenDisplay 会让按键之间出现可见延迟，长文本粘贴时尤其明显。
/// </summary>
internal sealed partial class X11KeySender : IDisposable
{
    /// <summary>Control_L 的 keysym。</summary>
    public const uint ControlLeft = 0xffe3;

    /// <summary>小写 v 的 keysym。</summary>
    public const uint V = 0x0076;

    public const uint Return = 0xff0d;

    public const uint BackSpace = 0xff08;

    private nint _display;

    private X11KeySender(nint display) => _display = display;

    public bool IsOpen => _display != 0;

    /// <summary>打开默认显示连接；没有 DISPLAY 或库缺失时返回 null。</summary>
    public static X11KeySender? TryOpen()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            return null;
        }

        try
        {
            var display = XOpenDisplay(0);
            return display == 0 ? null : new X11KeySender(display);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>按一下（按下 + 抬起）。</summary>
    public bool Tap(uint keysym) => Send(keysym, press: 1) && Send(keysym, press: 0);

    /// <summary>按住或抬起一个 keysym。</summary>
    public bool Send(uint keysym, int press)
    {
        if (_display == 0)
        {
            return false;
        }

        var code = XKeysymToKeycode(_display, keysym);
        if (code == 0)
        {
            return false;
        }

        XTestFakeKeyEvent(_display, code, press, 0);
        XFlush(_display);
        return true;
    }

    /// <summary>组合键：修饰键按下 → 主键按下抬起 → 修饰键抬起。</summary>
    public bool Chord(uint modifier, uint keysym)
    {
        if (!Send(modifier, press: 1))
        {
            return false;
        }

        try
        {
            return Tap(keysym);
        }
        finally
        {
            Send(modifier, press: 0);
        }
    }

    public void Dispose()
    {
        if (_display == 0)
        {
            return;
        }

        XCloseDisplay(_display);
        _display = 0;
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial byte XKeysymToKeycode(nint display, uint keysym);

    [LibraryImport("libXtst.so.6")]
    private static partial int XTestFakeKeyEvent(nint display, uint keycode, int isPress, ulong delay);
}
