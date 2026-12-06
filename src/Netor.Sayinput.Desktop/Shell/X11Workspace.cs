using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 让悬浮窗在 X11 的虚拟桌面切换后仍然可见。
/// <para>
/// 窗口置顶（<c>Topmost</c>）不等于跨桌面：切走桌面时整个桌面都不在合成里，再置顶也看不见。
/// </para>
/// <para>
/// <b>两件事要分清。</b>
/// 一是<b>归属</b>：窗口属于哪个桌面，只能靠 EWMH 消息声明，不是写属性——
/// 窗口管理器只在接管（manage）窗口时读一次 <c>_NET_WM_DESKTOP</c> 属性，
/// 那比 Avalonia 的 <c>Opened</c> 更早；事后写属性只留下「<c>xprop</c> 读得到、切桌面照样消失」的假象。
/// 二是窗口管理器<b>是否采纳</b>：这完全由它决定，客户端无从强制。
/// </para>
/// <para>
/// <b>实测结论（Mint 22.3 / Cinnamon / muffin）：粘性不被采纳。</b>
/// <c>_NET_WM_DESKTOP = 0xFFFFFFFF</c>、<c>_NET_WM_STATE_STICKY</c>、
/// <c>wmctrl -b add,sticky</c>、<c>xdotool set_desktop_for_window -1</c> 四种手段全部静默失败：
/// 属性留在原桌面号，有时还会被加上一条并无实效的 <c>_NET_WM_STATE_STICKY</c> 标记。
/// 连「先写属性再 unmap / map」也会被改写回原值。被采纳的只有<b>具体桌面号</b>。
/// 所以默认策略是<b>跟随</b>（<see cref="X11WorkspaceMode.Follow"/>）：
/// 先发粘性请求，让支持的窗口管理器自行采纳；再按需把窗口搬到当前桌面。
/// 见 <see cref="RegisterFollow"/> 与 <see cref="FollowCurrentDesktop"/>。
/// </para>
/// <para>
/// <b>为什么失败一律静默：</b>跨桌面只是体验增强，不是功能前置条件。
/// 缺 libX11、没有 DISPLAY、跑在 Wayland、XID 为 0 都属于正常情况，
/// 这些场景下抛异常只会把「窗口仍能正常显示」的可用状态变成启动失败。
/// </para>
/// </summary>
internal static partial class X11Workspace
{
    /// <summary>Xlib 的 <c>ClientMessage</c> 事件类型号。</summary>
    internal const int ClientMessageType = 33;

    /// <summary><c>_NET_WM_STATE_ADD</c>：在 <c>_NET_WM_STATE</c> 消息里表示「加上这个状态」。</summary>
    internal const nint NetWmStateAdd = 1;

    /// <summary><c>_NET_WM_STATE</c> 消息的 source indication：1 表示普通应用（2 是分页器代表用户操作）。</summary>
    internal const nint SourceApplication = 1;

    /// <summary><c>SubstructureNotifyMask | SubstructureRedirectMask</c>：改窗口管理的请求要发给重定向所有者。</summary>
    internal const nint WmEventMask = (1 << 19) | (1 << 20);

    /// <summary>
    /// X 的 <c>CurrentTime</c>。协议规定时间戳未知时填 0，由服务器取当前时间，
    /// 比在客户端凑一个 <c>XServerTime</c> 更不容易出错。
    /// </summary>
    private const nint CurrentTime = 0;

    /// <summary><c>XGetWindowProperty</c> 的返回码：<c>Success</c>。只把 0 当成功，其余一律当作读不到。</summary>
    internal const int PropertySuccess = 0;

    private const string NetWmDesktop = "_NET_WM_DESKTOP";
    private const string NetWmState = "_NET_WM_STATE";
    private const string NetWmStateSticky = "_NET_WM_STATE_STICKY";

    /// <summary>
    /// 「始终在其他窗口之上」。与 <c>Topmost</c> 的区别：EWMH 里这是一条<b>状态</b>，
    /// 窗口管理器收到后长期维护，不需要客户端周期性重申——这与 Windows 相反。
    /// 不这么发的话，X11 下顶层语义只靠 Avalonia 的属性，而同层窗口一旦被激活就会把面板压下去。
    /// </summary>
    internal const string NetWmStateAbove = "_NET_WM_STATE_ABOVE";

    /// <summary>
    /// 在窗口已经 map 之后调用（<c>Opened</c>）：
    /// 发归属与粘性两条消息；若策略是跟随，则把窗口登记进跟随列表并立刻对齐到当前桌面。
    /// </summary>
    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        // 开关在这里判：关闭时连 libX11 都不会被加载。
        var mode = X11WorkspacePolicy.Current();
        if (!X11WorkspacePolicy.ShouldApply(mode))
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

            // onlyIfExists = 1：非 EWMH 的窗口管理器上这些原子不存在，那就没必要发。
            var desktopAtom = XInternAtom(display, NetWmDesktop, onlyIfExists: 1);
            var stateAtom = XInternAtom(display, NetWmState, onlyIfExists: 1);
            var stickyAtom = XInternAtom(display, NetWmStateSticky, onlyIfExists: 1);
            var aboveAtom = XInternAtom(display, NetWmStateAbove, onlyIfExists: 1);

            if (desktopAtom == 0)
            {
                // 连 _NET_WM_DESKTOP 都没有：不是 EWMH 环境，跟随也无从谈起。
                return;
            }

            var root = XDefaultRootWindow(display);

            if (X11WorkspacePolicy.ShouldRequestSticky(mode))
            {
                // 1) 归属：桌面号填「所有桌面」。支持的窗口管理器据此把窗口标成 sticky。
                SendDesktopMessage(display, root, xid, desktopAtom, X11WorkspacePolicy.AllDesktops);

                // 2) 状态位：给只认 sticky 标志的窗口管理器补齐。
                if (stateAtom != 0 && stickyAtom != 0)
                {
                    SendStickyMessage(display, root, xid, stateAtom, stickyAtom);
                }
            }

            // 3) 层级：与桌面归属无关，所以不放在 ShouldRequestSticky 里。
            //    窗口管理器采纳后窗口就长期处于顶层，无需像 Windows 那样每 0.5 s 重申。
            if (stateAtom != 0 && aboveAtom != 0)
            {
                SendAboveMessage(display, root, xid, stateAtom, aboveAtom);
            }

            _ = XFlush(display);
        }
        catch (DllNotFoundException)
        {
            // 没有 libX11：Wayland、精简容器、headless 都可能。
            return;
        }
        catch (EntryPointNotFoundException)
        {
            // XSendEvent / XInternAtom 等符号缺失：库版本不匹配。
            return;
        }
        finally
        {
            if (display != 0)
            {
                _ = XCloseDisplay(display);
            }
        }

        // 临时连接已关闭，跟随列表另外持有一条常驻连接。
        if (X11WorkspacePolicy.ShouldFollow(mode))
        {
            RegisterFollow(xid);
        }
    }

    /// <summary>
    /// 请求把窗口归到指定桌面。
    /// <para>
    /// <c>data.l[1]</c> 按 EWMH 是时间戳，这里填 <c>CurrentTime</c>。
    /// 传 <c>0xFFFFFFFF</c> 表示「所有桌面」，传具体号码表示「搬到这个桌面」——
    /// 后者是 muffin 上唯一被采纳的形式。
    /// </para>
    /// </summary>
    private static void SendDesktopMessage(nint display, nint root, nint xid, nint desktopAtom, uint desktop)
    {
        var message = CreateClientMessage(xid, desktopAtom);
        message.Data0 = unchecked((nint)(long)desktop);
        message.Data1 = CurrentTime;
        _ = XSendEvent(display, root, propagate: 0, WmEventMask, ref message);
    }

    /// <summary>
    /// 请求给窗口加上 <c>_NET_WM_STATE_STICKY</c>。
    /// <c>data.l[1]</c> / <c>data.l[2]</c> 是两个状态槽，只填第一个，第二个留 0 表示空。
    /// </summary>
    private static void SendStickyMessage(nint display, nint root, nint xid, nint stateAtom, nint stickyAtom)
    {
        var message = CreateClientMessage(xid, stateAtom);
        message.Data0 = NetWmStateAdd;
        message.Data1 = stickyAtom;
        message.Data2 = 0;
        message.Data3 = SourceApplication;
        _ = XSendEvent(display, root, propagate: 0, WmEventMask, ref message);
    }

    /// <summary>请求给窗口加上 <c>_NET_WM_STATE_ABOVE</c>：始终在其他窗口之上。</summary>
    private static void SendAboveMessage(nint display, nint root, nint xid, nint stateAtom, nint aboveAtom)
    {
        var message = CreateClientMessage(xid, stateAtom);
        message.Data0 = NetWmStateAdd;
        message.Data1 = aboveAtom;
        message.Data2 = 0;
        message.Data3 = SourceApplication;
        _ = XSendEvent(display, root, propagate: 0, WmEventMask, ref message);
    }

    /// <summary>
    /// 客户端消息的公共部分。<c>SendEvent = 1</c>：这条事件是发出去的，不是收到的。
    /// </summary>
    private static XClientMessageEvent CreateClientMessage(nint window, nint messageType) => new()
    {
        Type = ClientMessageType,
        SendEvent = 1,
        Window = window,
        MessageType = messageType,
        Format = 32,
    };

    /// <summary>
    /// <c>XClientMessageEvent</c> 本体，外加补齐到 <c>XEvent</c> 的尾部。
    /// <para>
    /// <b>为什么必须补齐：</b><c>XEvent</c> 是 <c>long pad[24]</c> 大小的联合体（64 位 192 字节、32 位 96 字节），
    /// <c>XSendEvent</c> 收到指针后整块拷贝这么多字节。事件体自身只有 96 字节，
    /// 不补齐就是从栈上多读 96 字节——多数时候读到的垃圾不影响发送，但属于越界读。
    /// </para>
    /// <para>
    /// 补齐用 12 个 <c>nint</c> 而不是写死 192：32 位下 48 + 48 = 96，正好等于 32 位 <c>XEvent</c>，
    /// 两种字长共用同一份声明，不用按平台切常量。
    /// </para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct XClientMessageEvent
    {
        public int Type;
        public nint Serial;
        public int SendEvent;
        public nint Display;
        public nint Window;
        public nint MessageType;
        public int Format;
        public nint Data0;
        public nint Data1;
        public nint Data2;
        public nint Data3;
        public nint Data4;
        public XEventTail Padding;
    }

    /// <summary><c>XEvent</c> 尾部补齐：12 个 <c>nint</c> = 64 位 96 字节、32 位 48 字节。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct XEventTail
    {
        public nint Word0;
        public nint Word1;
        public nint Word2;
        public nint Word3;
        public nint Word4;
        public nint Word5;
        public nint Word6;
        public nint Word7;
        public nint Word8;
        public nint Word9;
        public nint Word10;
        public nint Word11;
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial nint XDefaultRootWindow(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);

    [LibraryImport("libX11.so.6")]
    private static partial int XFree(nint data);

    /// <summary>
    /// 读一条 CARDINAL 属性。只取第一项——本文件要读的桌面号都是单值。
    /// <para>
    /// 注意 <c>format == 32</c> 时返回的数组元素是 C 的 <c>long</c>，
    /// 只有低 32 位有效，所以按 <see cref="Marshal.ReadInt32(nint)"/> 读再转 <c>uint</c>。
    /// </para>
    /// </summary>
    private static bool TryReadCardinal(nint display, nint window, nint atom, out uint value)
    {
        value = 0;
        var status = XGetWindowProperty(
            display,
            window,
            atom,
            longOffset: 0,
            longLength: 1,
            delete: 0,
            reqType: 0,
            out var actualType,
            out var format,
            out var items,
            out var bytesAfter,
            out var data);

        if (status != PropertySuccess || data == 0)
        {
            return false;
        }

        try
        {
            // actualType == 0（None）表示属性不存在；items == 0 表示空值，两种情况都不当成功。
            if (actualType == 0 || items == 0 || format != 32)
            {
                return false;
            }

            value = unchecked((uint)Marshal.ReadInt32(data));
            return true;
        }
        finally
        {
            _ = XFree(data);
        }
    }

    [LibraryImport("libX11.so.6")]
    private static partial int XGetWindowProperty(
        nint display,
        nint window,
        nint property,
        nint longOffset,
        nint longLength,
        int delete,
        nint reqType,
        out nint actualType,
        out int actualFormat,
        out nuint items,
        out nuint bytesAfter,
        out nint data);

    [LibraryImport("libX11.so.6")]
    private static partial int XSendEvent(
        nint display,
        nint window,
        int propagate,
        nint eventMask,
        ref XClientMessageEvent @event);
}
