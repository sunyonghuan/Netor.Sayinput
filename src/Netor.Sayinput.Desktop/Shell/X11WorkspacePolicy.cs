namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// X11 下悬浮窗是否跟随所有虚拟桌面。
/// <para>
/// 切工作区后胶囊与面板消失，是 EWMH 默认行为：窗口属于创建它时所在的那个桌面。
/// 要让它留在所有桌面上，必须显式声明 <c>_NET_WM_DESKTOP = 0xFFFFFFFF</c>。
/// </para>
/// </summary>
public enum X11WorkspaceMode
{
    /// <summary>默认：写入「所有桌面」。绝大多数用户要的就是这个。</summary>
    Sticky,

    /// <summary>完全不干预，回到「只在启动工作区显示」的旧行为。</summary>
    Off,
}

/// <summary>
/// 解析 X11 跨工作区策略。做成可切换是因为各窗口管理器的 EWMH 支持程度不一致：
/// 在不是所有桌面都能实测的前提下，必须给用户一个不必重新编译就能关掉的开关。
/// <para>
/// 与 <see cref="X11DecorationPolicy"/> 同构：环境变量 <c>SAYINPUT_X11_WORKSPACE</c> 只作用于本进程，适合排障时临时试。
/// </para>
/// <para>
/// 纯函数、不读环境、不碰平台 API：默认值、优先级与大小写规则全部可单测，
/// 真机行为只取决于"是否写入了属性"，两件事分开验证。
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
    /// 其它（含未设置）→ <see cref="X11WorkspaceMode.Sticky"/>。
    /// </summary>
    public static X11WorkspaceMode Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return X11WorkspaceMode.Sticky;
        }

        var value = configured.Trim();
        return value.Equals("0", StringComparison.Ordinal)
               || value.Equals("false", StringComparison.OrdinalIgnoreCase)
               || value.Equals("off", StringComparison.OrdinalIgnoreCase)
               || value.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? X11WorkspaceMode.Off
            : X11WorkspaceMode.Sticky;
    }

    /// <summary>当前进程生效的策略。</summary>
    public static X11WorkspaceMode Current() =>
        Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>该策略下是否应当写入「所有桌面」。</summary>
    public static bool ShouldApply(X11WorkspaceMode mode) => mode == X11WorkspaceMode.Sticky;
}
