using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 悬浮层（胶囊 + 玻璃面板）的配色，取值逐项对应原型
/// <c>docs/界面原型/胶囊与面板动效.html</c> 的 <c>:root</c> 与各层声明：
/// 主色 <c>#83DEC0</c>、墨色 <c>#E9F6F1</c>、弱色 <c>#8FA8A0</c>、告警 <c>#E8B664</c>、失败 <c>#EE8585</c>，
/// 玻璃 <c>rgba(30,43,40,.74) → rgba(17,26,25,.68)</c>，描边 <c>rgba(131,222,192,.2)</c>。
/// <para>
/// 悬浮层不跟随系统深浅主题。原型只有一套深色配色，胶囊要盖在任何桌面之上，
/// 浅色玻璃压在浅色壁纸上会整块糊掉、白内圆也会失去「内嵌凹槽」的层次。
/// 因此这里只提供一套深色取值；系统主题只影响主窗口，不影响悬浮层。
/// </para>
/// <para>
/// 高对比模式仍然单独处理：退回纯黑底 + 纯白描边，并放弃半透明玻璃——
/// 半透明叠加在高对比主题里无法保证对比度。
/// </para>
/// </summary>
public readonly record struct OverlayPalette(
    Color Accent,
    Color Ink,
    Color Muted,
    Color Warn,
    Color Err,
    Color CoreTop,
    Color CoreBottom,
    Color CoreBorder,
    Color GlassTop,
    Color GlassBottom,
    Color GlassBorder,
    Color SealedInk,
    Color BoxShadow,
    Color CoreShadow,
    Color CoreHighlight,
    Color ActionBorder,
    Color ActionFill,
    Color ActionInk,
    Color ActionHoverBorder,
    Color ActionHoverFill,
    Color DividerAccent,
    Color DividerMid,
    Color DividerEnd)
{
    /// <summary>
    /// 原型取值。<c>rgba(30,43,40,.74)</c> 的 alpha 是 <c>0.74 × 255 = 188.7 → 189</c>，
    /// <c>.68 → 173</c>，<c>.2 → 51</c>，<c>.44 → 112</c>，<c>.5 → 128</c>，<c>.12 → 31</c>，<c>.14 → 36</c>，<c>.06 → 15</c>。
    /// 这些换算不要改成「看起来差不多」的整数：玻璃明度一旦偏一点，整块的质感就变了。
    /// </summary>
    public static OverlayPalette Dark { get; } = new(
        Accent: Color.Parse("#83DEC0"),
        Ink: Color.Parse("#E9F6F1"),
        Muted: Color.Parse("#8FA8A0"),
        Warn: Color.Parse("#E8B664"),
        Err: Color.Parse("#EE8585"),
        CoreTop: Color.Parse("#2A3330"),
        CoreBottom: Color.Parse("#141A18"),
        CoreBorder: Color.FromArgb(82, 131, 222, 192),
        GlassTop: Color.FromArgb(189, 30, 43, 40),
        GlassBottom: Color.FromArgb(173, 17, 26, 25),
        GlassBorder: Color.FromArgb(51, 131, 222, 192),
        SealedInk: Color.Parse("#8FF5D4"),
        BoxShadow: Color.FromArgb(112, 0, 0, 0),
        CoreShadow: Color.FromArgb(128, 0, 0, 0),
        CoreHighlight: Color.FromArgb(31, 255, 255, 255),
        ActionBorder: Color.FromArgb(36, 255, 255, 255),
        ActionFill: Color.FromArgb(15, 255, 255, 255),
        ActionInk: Color.Parse("#DFEEE8"),
        ActionHoverBorder: Color.FromArgb(115, 131, 222, 192),
        ActionHoverFill: Color.FromArgb(36, 131, 222, 192),
        DividerAccent: Color.FromArgb(87, 131, 222, 192),
        DividerMid: Color.FromArgb(33, 255, 255, 255),
        DividerEnd: Color.FromArgb(8, 255, 255, 255));

    /// <summary>高对比：纯黑玻璃 + 纯白描边，主色不动（它本身已满足对比度）。</summary>
    public static OverlayPalette HighContrast { get; } = Dark with
    {
        Ink = Colors.White,
        Muted = Colors.White,
        SealedInk = Colors.White,
        GlassTop = Color.FromArgb(255, 0, 0, 0),
        GlassBottom = Color.FromArgb(255, 0, 0, 0),
        GlassBorder = Colors.White,
        BoxShadow = Colors.Transparent,
        CoreTop = Color.FromArgb(255, 0, 0, 0),
        CoreBottom = Color.FromArgb(255, 0, 0, 0),
        CoreBorder = Colors.White,
        CoreShadow = Colors.Transparent,
        CoreHighlight = Colors.Transparent,
        ActionBorder = Colors.White,
        ActionFill = Color.FromArgb(255, 0, 0, 0),
        ActionInk = Colors.White,
        DividerAccent = Colors.White,
        DividerMid = Colors.White,
        DividerEnd = Colors.White,
    };

    /// <summary>悬浮层配色：只有一套，<paramref name="highContrast"/> 决定是否退到纯黑白。</summary>
    public static OverlayPalette Floating(bool highContrast) => highContrast ? HighContrast : Dark;

    /// <summary>主色按透明度取用：胶囊的分层描边全靠它，避免每层再写一套颜色。</summary>
    public static Color Fade(Color color, double opacity)
    {
        var alpha = (byte)Math.Clamp((int)Math.Round(color.A * Math.Clamp(opacity, 0, 1)), 0, 255);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
