using Avalonia;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop;

public static class Program
{
    public static IServiceProvider Services { get; private set; } = null!;

    public static string UserDataDirectory { get; private set; } = "";

    [STAThread]
    public static void Main(string[] args)
    {
        var install = AppContext.BaseDirectory;
        UserDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Sayinput");
        Directory.CreateDirectory(UserDataDirectory);
        var options = LoadOptions(install, UserDataDirectory);
        Services = CompositionRoot.Build(options, install, UserDataDirectory);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseArc(arc => arc.UseArcControls().WithTheme(theme => theme.Appearance(ArcAppearance.System)))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static AppOptions LoadOptions(string install, string userData)
    {
        try
        {
            new DirectoryInitializer(install, userData, NullLogger<DirectoryInitializer>.Instance)
                .EnsureInitialized();
            return new JsonAppSettings(
                Path.Combine(userData, "config.json"),
                [new V1ToV2ConfigMigrator()],
                NullLogger<JsonAppSettings>.Instance).Current;
        }
        catch (Exception)
        {
            return new AppOptions();
        }
    }
}
