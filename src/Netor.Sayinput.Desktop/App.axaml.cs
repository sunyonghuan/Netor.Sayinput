using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop;

public partial class App : Avalonia.Application
{
    private DesktopSession? _session;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _session = new DesktopSession(Program.Services, Program.UserDataDirectory);
            if (!_session.Start())
            {
                desktop.Shutdown(0);
                return;
            }

            desktop.ShutdownRequested += (_, _) => _session.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
