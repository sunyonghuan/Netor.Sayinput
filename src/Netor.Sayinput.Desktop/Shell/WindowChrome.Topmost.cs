using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// Windows 上的「再压回顶层」。
/// <para>
/// <b>Avalonia 的属性为什么不够：</b><c>Topmost="True"</c> 只在设置那一刻把窗口放进
/// 置顶层，之后系统里发生的层级变化它不会再管。能盖住面板的正是同属置顶层的窗口
/// （后启动的置顶窗、被用户手动「保持在其他窗口前面」的程序）：置顶只决定两个层之间的先后，
/// 同一层内部的顺序由激活历史决定，后激活的压在先激活的上面。
/// </para>
/// <para>
/// <b>还有一个本项目自己的坑：</b><see cref="ApplyFloating"/> 在窗口已 map 之后用
/// <c>SetWindowLongPtr</c> 补 <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c>。改扩展样式之后
/// 系统会让窗口重新走一遍边框计算，Z 序随之被打回普通层——属性里写的置顶就此失效，
/// 表现为「面板刚出来是在最前面，点一下设置窗口就被压住了」。所以必须在改样式之后
/// 立刻带 <c>SWP_FRAMECHANGED</c> 重新断言一次。
/// </para>
/// <para>
/// <b>为什么用 <c>HWND_TOPMOST</c>：</b>它把窗口重新提到置顶层首位并同时抬高 Z 序，
/// 是系统层面唯一不给对方留下「再来一次」的口子；<c>BringWindowToTop</c> 只动 Z 序不改层，
/// 对已经跑到普通层的窗口无效。
/// </para>
/// <para>
/// <b>为什么带 <c>SWP_NOACTIVATE</c> 且从不接受焦点：</b>悬浮窗用 <c>NOACTIVATE</c> 样式是故意的——
/// 一激活就会把用户正打字的那个输入框的焦点抢走，回填随之落空。这里只改层级，不碰焦点。
/// </para>
/// <para>
/// <b>为什么失败一律静默：</b>置顶是体验增强，不是功能前置条件。窗口已销毁、句柄尚未创建
/// 都属于正常时序，抛异常会把「面板仍能正常显示」变成崩溃。
/// </para>
/// </summary>
internal static partial class WindowChrome
{
    /// <summary><c>SetWindowPos</c> 的 <c>hWndInsertAfter</c>：置顶层首位。</summary>
    internal static readonly nint HwndTopmost = -1;

    /// <summary><c>SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE</c>：只改层级，不动几何也不抢焦点。</summary>
    internal const uint TopmostFlags = 0x0001 | 0x0002 | 0x0010;

    /// <summary><c>SWP_FRAMECHANGED</c>：让改过的扩展样式真正生效，顺带重排 Z 序。</summary>
    internal const uint FrameChangedFlag = 0x0020;

    /// <summary>
    /// 把窗口再压回置顶层。周期性调用用这个重载：
    /// 带 <c>SWP_FRAMECHANGED</c> 会触发一次非客户区重算，没必要每半秒做一次。
    /// </summary>
    public static void EnsureTopmost(Window window) => Reassert(window, frameChanged: false);

    /// <summary>改完扩展样式后调：样式要 <c>SWP_FRAMECHANGED</c> 才被采纳，同时把窗口压回置顶层。</summary>
    public static void EnsureTopmost(Window window, bool frameChanged) => Reassert(window, frameChanged);

    private static void Reassert(Window window, bool frameChanged)
    {
        if (!OperatingSystem.IsWindows() || window is null)
        {
            return;
        }

        var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0)
        {
            return;
        }

        var flags = frameChanged ? TopmostFlags | FrameChangedFlag : TopmostFlags;
        try
        {
            _ = SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, flags);
        }
        catch (DllNotFoundException)
        {
            return;
        }
        catch (EntryPointNotFoundException)
        {
            return;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);
}
