using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 把悬浮窗钉到所有 X11 虚拟桌面（<c>_NET_WM_DESKTOP = 0xFFFFFFFF</c>）。
/// <para>
/// 只做一件事：向窗口管理器声明"这个窗口属于所有桌面"。窗口置顶（<c>Topmost</c>）不等于跨工作区，
/// 切走工作区时整个桌面都不在合成里，再置顶也看不见。
/// </para>
/// <para>
/// <b>为什么写属性而不发 <c>_NET_WM_STATE</c> 消息：</b>
/// EWMH 允许客户端为自己的窗口设置 <c>_NET_WM_DESKTOP</c>，窗口管理器读取后接管；
/// 而 <c>_NET_WM_STATE</c> 归窗口管理器维护，客户端必须发 ClientMessage 请求，直接写属性会被覆盖。
/// 前者只需一次属性写入，代码量与失败面都小得多。
/// </para>
/// <para>
/// <b>为什么失败一律静默：</b>跨工作区只是体验增强，不是功能前置条件。
/// 缺 libX11、没有 DISPLAY、跑在 Wayland、XID 为 0 都属于正常情况，
/// 这些场景下抛异常只会把"窗口仍能正常显示"的可用状态变成启动失败。
/// </para>
/// </summary>
internal static partial class X11Workspace
{
    /// <summary>Xlib 的 <c>XA_CARDINAL</c>。</summary>
    private const nint XACardinal = 6;

    /// <summary>Xlib 的 <c>PropModeReplace</c>。</summary>
    private const int PropModeReplace = 0;

    private const string NetWmDesktop = "_NET_WM_DESKTOP";

    /// <summary>
    /// 把窗口钉到所有桌面。必须在窗口已 map 之后调用（<c>Opened</c>），
    /// 否则属性会在映射时被窗口管理器的初始值覆盖。
    /// </summary>
    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        // 开关在这里判：关闭时连 libX11 都不会被加载。
        if (!X11WorkspacePolicy.ShouldApply(X11WorkspacePolicy.Current()))
        {
            return;
        }

        var xid = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (xid == 0)
        {
            return;
        }

        // XOpenDisplay 的原型是 nint → nint，这里必须用 nint 而不是 int：
        // 写成 int 会变成一次窄化转换，64 位平台上的显示连接句柄可能被截断。
        nint display = 0;
        try
        {
            display = XOpenDisplay(0);
            if (display == 0)
            {
                return;
            }

            var atom = XInternAtom(display, NetWmDesktop, onlyIfExists: 0);
            if (atom == 0)
            {
                return;
            }

            // format 32 的元素在 Xlib 里是 long，不是 int：
            // 64 位平台上传 4 字节会把相邻内存当数据读，属性值就变成随机数。
            // unchecked 是必需的：0xFFFFFFFF 在 32 位 nint 上超出正数范围，
            // 两种字长下低 32 位的位模式都是全 1，Xlib 只看这 32 位。
            var desktop = unchecked((nint)X11WorkspacePolicy.AllDesktops);
            _ = XChangeProperty(
                display,
                xid,
                atom,
                XACardinal,
                32,
                PropModeReplace,
                ref desktop,
                1);
            _ = XFlush(display);
        }
        catch (DllNotFoundException)
        {
            // 没有 libX11：Wayland、精简容器、headless 都可能。
        }
        catch (EntryPointNotFoundException)
        {
            // XChangeProperty 等符号缺失：库版本不匹配。
        }
        finally
        {
            if (display != 0)
            {
                _ = XCloseDisplay(display);
            }
        }
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);

    [LibraryImport("libX11.so.6")]
    private static partial int XChangeProperty(
        nint display,
        nint window,
        nint property,
        nint type,
        int format,
        int mode,
        ref nint data,
        int elementCount);
}
