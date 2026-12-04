namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// X11 由谁画窗口装饰。双层标题栏的成因是两头都在画：
/// ArcWindow 自绘 Arc 标题栏，X11 的窗口管理器又画一层服务端装饰。
/// </summary>
public enum X11DecorationMode
{
    /// <summary>默认：由 Avalonia 接管装饰，只留 Arc 自绘的那一条。</summary>
    Drawn,

    /// <summary>交回窗口管理器画装饰，同时让 Arc 不画标题栏。</summary>
    System,
}

/// <summary>
/// 解析 X11 装饰策略。做成可切换而不是写死，是因为各家窗口管理器的 CSD 支持程度不一样：
/// 在不是所有桌面都能实测的前提下，必须给用户一个不必重新编译就能改的开关。
/// <para>
/// 优先级：环境变量 <c>SAYINPUT_X11_CSD</c>（<c>1</c> / <c>0</c>）高于默认值。
/// 环境变量只作用于本进程，适合排障时临时试。
/// </para>
/// </summary>
public static class X11DecorationPolicy
{
    public const string EnvironmentVariable = "SAYINPUT_X11_CSD";

    /// <summary>
    /// 读取策略。取值：
    /// <c>0</c> / <c>false</c> / <c>system</c> → <see cref="X11DecorationMode.System"/>；
    /// 其它（含未设置）→ <see cref="X11DecorationMode.Drawn"/>。
    /// </summary>
    public static X11DecorationMode Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return X11DecorationMode.Drawn;
        }

        var value = configured.Trim();
        return value.Equals("0", StringComparison.Ordinal)
               || value.Equals("false", StringComparison.OrdinalIgnoreCase)
               || value.Equals("system", StringComparison.OrdinalIgnoreCase)
            ? X11DecorationMode.System
            : X11DecorationMode.Drawn;
    }

    /// <summary>当前进程生效的策略。</summary>
    public static X11DecorationMode Current() =>
        Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>该策略下是否由 Avalonia 接管装饰（即打开 X11 的 EnableDrawnDecorations）。</summary>
    public static bool UsesDrawnDecorations(X11DecorationMode mode) => mode == X11DecorationMode.Drawn;
}
