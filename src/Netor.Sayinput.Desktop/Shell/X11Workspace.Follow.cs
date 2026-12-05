using Avalonia.Threading;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 「跟随当前虚拟桌面」：<see cref="X11Workspace"/> 的可选一半。
/// <para>
/// 只对 <see cref="X11WorkspaceMode.Follow"/> 生效。轮询根窗口的 <c>_NET_CURRENT_DESKTOP</c>，
/// 发现某个已登记窗口不在当前桌面、又没被窗口管理器标成粘性时，把它搬过去。
/// </para>
/// <para>
/// <b>为什么轮询而不是监听事件：</b>监听需要另开线程 + 事件循环 + 独立的 Xlib 连接，
/// 而这里每次只需读一个只读属性，且必须在 UI 线程上顺带发出搬迁消息（同一线程、同一条连接，
/// 不必引入 <c>XInitThreads</c>）。数量级是每秒几次本地属性读，代价可以忽略。
/// </para>
/// <para>
/// <b>每次都重读窗口归属，不缓存：</b>粘性请求是异步的，窗口管理器可能稍后才采纳；
/// 每次现读现判，被采纳的窗口读到 <c>0xFFFFFFFF</c> 就自动跳过，两条路径不会互相拆台，
/// 也不需要预设「多久之后算采纳」这种脆弱的时间假设。
/// </para>
/// </summary>
internal static partial class X11Workspace
{
    /// <summary>轮询间隔。切桌面是人工操作，400 ms 内对齐就察觉不到延迟。</summary>
    internal const int FollowIntervalMilliseconds = 400;

    /// <summary>读属性连续失败多少次就放弃这个窗口（窗口被销毁后 <c>BadWindow</c> 会一直失败）。</summary>
    private const int FollowFailureLimit = 3;

    private const string NetCurrentDesktop = "_NET_CURRENT_DESKTOP";

    private static readonly object FollowGate = new();

    /// <summary>已登记窗口 → 连续读取失败次数。</summary>
    private static readonly Dictionary<nint, int> FollowWindows = [];

    private static nint _followDisplay;
    private static nint _followRoot;
    private static nint _followDesktopAtom;
    private static nint _followCurrentAtom;
    private static DispatcherTimer? _followTimer;
    private static bool _followUnavailable;

    /// <summary>
    /// 登记一个要跟随的窗口，并在首次登记时启动轮询。
    /// 调用方已在 <see cref="Apply"/> 里发过粘性请求，这里只负责「搬」。
    /// </summary>
    private static void RegisterFollow(nint xid)
    {
        lock (FollowGate)
        {
            if (_followUnavailable)
            {
                return;
            }

            FollowWindows[xid] = 0;

            if (_followTimer is not null)
            {
                return;
            }

            if (!TryOpenFollowDisplay())
            {
                // 打不开就整条路放弃：再试也不会成功，而每秒重试只会刷日志。
                _followUnavailable = true;
                FollowWindows.Clear();
                return;
            }

            _followTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FollowIntervalMilliseconds) };
            _followTimer.Tick += (_, _) => FollowCurrentDesktop();
            _followTimer.Start();
        }

        // 首次立刻对齐，不等第一个 tick：窗口刚显示时通常就在当前桌面，这一步多数是空操作，
        // 但面板是懒创建——它第一次显示时用户可能早就切到别的桌面了。
        FollowCurrentDesktop();
    }

    /// <summary>窗口关闭时注销，避免继续对已销毁的 XID 读属性。</summary>
    public static void Detach(Avalonia.Controls.Window window)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var xid = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (xid == 0)
        {
            return;
        }

        lock (FollowGate)
        {
            _ = FollowWindows.Remove(xid);
        }
    }

    private static bool TryOpenFollowDisplay()
    {
        _followDisplay = XOpenDisplay(0);
        if (_followDisplay == 0)
        {
            return false;
        }

        _followRoot = XDefaultRootWindow(_followDisplay);
        _followDesktopAtom = XInternAtom(_followDisplay, NetWmDesktop, onlyIfExists: 1);
        _followCurrentAtom = XInternAtom(_followDisplay, NetCurrentDesktop, onlyIfExists: 1);

        if (_followDesktopAtom == 0 || _followCurrentAtom == 0)
        {
            _ = XCloseDisplay(_followDisplay);
            _followDisplay = 0;
            return false;
        }

        return true;
    }

    /// <summary>读一次当前桌面，把落在其它桌面上的已登记窗口搬过来。</summary>
    private static void FollowCurrentDesktop()
    {
        if (_followDisplay == 0)
        {
            return;
        }

        try
        {
            if (!TryReadCardinal(_followDisplay, _followRoot, _followCurrentAtom, out var current))
            {
                return;
            }

            nint[] windows;
            lock (FollowGate)
            {
                windows = [.. FollowWindows.Keys];
            }

            foreach (var window in windows)
            {
                if (!TryReadCardinal(_followDisplay, window, _followDesktopAtom, out var own))
                {
                    CountFailure(window);
                    continue;
                }

                ResetFailure(window);

                // 已被窗口管理器采纳粘性：它在所有桌面上，不能再用具体桌面号覆盖。
                if (own == X11WorkspacePolicy.AllDesktops || own == current)
                {
                    continue;
                }

                SendDesktopMessage(_followDisplay, _followRoot, window, _followDesktopAtom, current);
            }

            _ = XFlush(_followDisplay);
        }
        catch (DllNotFoundException)
        {
            _followUnavailable = true;
        }
        catch (EntryPointNotFoundException)
        {
            _followUnavailable = true;
        }
    }

    private static void CountFailure(nint window)
    {
        lock (FollowGate)
        {
            if (!FollowWindows.TryGetValue(window, out var failures))
            {
                return;
            }

            if (failures + 1 >= FollowFailureLimit)
            {
                // 窗口已销毁：继续读只会每次都产生一条 X 错误，直接放弃。
                _ = FollowWindows.Remove(window);
                return;
            }

            FollowWindows[window] = failures + 1;
        }
    }

    private static void ResetFailure(nint window)
    {
        lock (FollowGate)
        {
            if (FollowWindows.ContainsKey(window))
            {
                FollowWindows[window] = 0;
            }
        }
    }
}
