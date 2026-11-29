using Avalonia;
using Avalonia.Styling;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>深色主题切换。Arc 外观和 Fluent 变体一起换，按钮才不会停在浅色。</summary>
public static class ThemeAppearance
{
    public static void Apply(bool dark)
    {
        ArcTheme.Manager.Apply(theme => theme.Appearance(dark ? ArcAppearance.Dark : ArcAppearance.Light));
        SyncFluent(dark);
    }

    public static void SyncFluent(bool dark)
    {
        if (Avalonia.Application.Current is { } app)
        {
            app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }


    public static void Toggle() => Apply(!ArcTheme.Manager.IsDark);

    public static string Label => ArcTheme.Manager.IsDark ? "深色" : "浅色";
}
