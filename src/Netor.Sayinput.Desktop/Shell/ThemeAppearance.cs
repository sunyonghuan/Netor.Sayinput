using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>深色主题切换。只改 Arc 外观，不改配置文件。</summary>
public static class ThemeAppearance
{
    public static void Apply(bool dark) =>
        ArcTheme.Manager.Apply(theme => theme.Appearance(dark ? ArcAppearance.Dark : ArcAppearance.Light));

    public static void Toggle() => Apply(!ArcTheme.Manager.IsDark);

    public static string Label => ArcTheme.Manager.IsDark ? "深色" : "浅色";
}
