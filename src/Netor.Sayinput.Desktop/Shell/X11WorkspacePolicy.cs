namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// X11 下悬浮窗跨虚拟桌面的策略。
/// <para>
/// 切工作区后胶囊与面板消失，是 EWMH 默认行为：窗口属于创建它时所在的那个桌面。
/// </para>
/// <para>
/// <b>默认不是「粘性」而是「跟随」，这是实测结论，不是偏好。</b>
/// 在 Linux Mint 22.3（Cinnamon / muffin）上，运行期请求粘性被静默拒绝：
/// 发 <c>_NET_WM_DESKTOP = 0xFFFFFFFF</c>、<c>_NET_WM_STATE_STICKY</c>、
/// <c>wmctrl -b add,sticky</c>、<c>xdotool set_desktop_for_window -1</c> 四种手段全部无效，
/// 属性仍是具体桌面号；先把属性改成 <c>0xFFFFFFFF</c> 再 unmap / map 也会被改写回原桌面号。
/// 唯一被采纳的是<b>具体桌面号</b>：<c>xdotool set_desktop_for_window &lt;xid&gt; 0</c> 立即生效。
/// 所以 muffin 上只能「切桌面时把窗口搬过去」。
/// </para>
/// </summary>
public enum X11WorkspaceMode
{
    /// <summary>
    /// 默认：跟随当前虚拟桌面。
    /// 先发粘性请求（支持粘性的窗口管理器会直接采纳），再把窗口搬到当前桌面。
    /// 搬家前会重读窗口归属，已被采纳粘性的窗口不动，两条路径不会互相打架。
    /// </summary>
    Follow,

    /// <summary>
    /// 只发粘性请求，不搬窗口。给确认支持 <c>_NET_WM_STATE_STICKY</c> 的窗口管理器用；
    /// 在不支持的环境下等价于关闭。
    /// </summary>
    Sticky,

    /// <summary>完全不干预，回到「只在启动工作区显示」的行为。</summary>
    Off,
}

/// <summary>
/// 解析 X11 跨工作区策略。做成可切换是因为各窗口管理器的 EWMH 支持程度不一致：
/// 在不是所有桌面都能实测的前提下，必须给用户一个不必重新编译就能关掉的开关。
/// <para>
/// 与 <see cref="X11DecorationPolicy"/> 同构：环境变量 <c>SAYINPUT_X11_WORKSPACE</c> 只作用于本进程，适合排障时临时试。
/// </para>
/// <para>
/// 纯函数、不读环境、不碰平台 API：默认值、优先级与大小写规则全部可单测；
/// 真机行为只取决于「消息有没有被采纳」，两件事分开验证。
/// </para>
/// </summary>
public static class X11WorkspacePolicy
{
    public const string EnvironmentVariable = "SAYINPUT_X11_WORKSPACE";

    /// <summary>
    /// EWMH 约定：把窗口钉到所有桌面的取值。
    /// <para>
    /// 数值来自 <c>_NET_WM_DESKTOP</c> 规范（32 位无符号最大值）。
    /// 用 <c>const</c> 而不是运行时算，是为了让测试能直接断言这个字面量——
    /// 写错一位就不会生效，而"没生效"在真机上表现为"窗口还是不见了"，很难反推。
    /// </para>
    /// </summary>
    public const uint AllDesktops = 0xFFFFFFFF;

    /// <summary>
    /// 读取策略。取值：
    /// <c>0</c> / <c>false</c> / <c>off</c> / <c>none</c> → <see cref="X11WorkspaceMode.Off"/>；
    /// <c>sticky</c> → <see cref="X11WorkspaceMode.Sticky"/>；
    /// 其它（含未设置）→ <see cref="X11WorkspaceMode.Follow"/>。
    /// </summary>
    public static X11WorkspaceMode Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return X11WorkspaceMode.Follow;
        }

        var value = configured.Trim();
        if (value.Equals("0", StringComparison.Ordinal)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value.Equals("off", StringComparison.OrdinalIgnoreCase)
            || value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return X11WorkspaceMode.Off;
        }

        // 只有明确写 sticky 才走纯粘性：认不出的值按默认（跟随）走，不静默失效。
        return value.Equals("sticky", StringComparison.OrdinalIgnoreCase)
            ? X11WorkspaceMode.Sticky
            : X11WorkspaceMode.Follow;
    }

    /// <summary>当前进程生效的策略。</summary>
    public static X11WorkspaceMode Current() =>
        Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>该策略下是否需要碰 X11。关闭时连 libX11 都不加载。</summary>
    public static bool ShouldApply(X11WorkspaceMode mode) => mode != X11WorkspaceMode.Off;

    /// <summary>
    /// 该策略下是否要发粘性请求。
    /// <see cref="X11WorkspaceMode.Follow"/> 也发：支持粘性的窗口管理器会直接采纳，
    /// 之后由跟随逻辑重读归属自动让路。
    /// </summary>
    public static bool ShouldRequestSticky(X11WorkspaceMode mode) => mode != X11WorkspaceMode.Off;

    /// <summary>该策略下是否要跟着当前桌面搬窗口。</summary>
    public static bool ShouldFollow(X11WorkspaceMode mode) => mode == X11WorkspaceMode.Follow;
}
