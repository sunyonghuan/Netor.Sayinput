using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Netor.Model3D.DreamStudio.Workbench;
using TKCode.Arc;

namespace Netor.Model3D.DreamStudio;

internal sealed class Program : Application
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<Program>()
        .UsePlatformDetect()
        .UseArc(arc => arc.UseArcControls().UseArcGraphics3D()
            .WithTheme(theme => theme.Appearance(ArcAppearance.Dark).Accent(StudioPalette.Accent)))
        .StartWithClassicDesktopLifetime(args);

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new StudioWindow(ResolveInitialFolder(desktop.Args));
        base.OnFrameworkInitializationCompleted();
    }

    private static string? ResolveInitialFolder(string[]? args)
    {
        if (args is null) return null;
        foreach (string arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith('-')) continue;
            return Directory.Exists(arg) ? arg : null;
        }
        return null;
    }
}
