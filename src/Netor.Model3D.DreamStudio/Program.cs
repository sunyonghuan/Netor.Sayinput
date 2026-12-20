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
        {
            if (ResolveShapeLaunch(desktop.Args, AppContext.BaseDirectory) is { } shapePath)
                desktop.MainWindow = StudioWindow.OpenShapeMesh(shapePath);
            else if (ResolveStudioMesh(desktop.Args) is { } path)
                desktop.MainWindow = StudioWindow.OpenReference(path);
            else if (desktop.Args is ["--mesh", .. var paths])
                desktop.MainWindow = new ReferenceMeshWindow(paths);
            else
                desktop.MainWindow = new StudioWindow(ResolveInitialFolder(desktop.Args));
        }
        base.OnFrameworkInitializationCompleted();
    }

    // 无参始终进入调参模式，缺失或损坏由异步加载提示，不能误打开旧工作包。
    internal static string? ResolveShapeLaunch(string[]? args, string baseDirectory) =>
        args is null or [] ? Path.Combine(baseDirectory, "models", "02-Hairless.obj") : ResolveShapeMesh(args);

    // null 表示未请求；显式请求但参数错误留在对应预览入口，不能误打开工作包。
    internal static string? ResolveStudioMesh(string[]? args) => ResolveMeshPath(args, "--studio-mesh");
    internal static string? ResolveShapeMesh(string[]? args) => ResolveMeshPath(args, "--shape-mesh");

    private static string? ResolveMeshPath(string[]? args, string option)
    {
        if (args is null || !args.Contains(option, StringComparer.OrdinalIgnoreCase)) return null;
        return args is [var flag, var path] && flag.Equals(option, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(path) && !path.StartsWith("--", StringComparison.Ordinal)
            ? path : string.Empty;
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
