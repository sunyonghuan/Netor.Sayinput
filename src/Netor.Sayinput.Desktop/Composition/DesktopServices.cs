using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>桌面壳层要用的服务。只在组合根里解析，避免会话自己查找。</summary>
public sealed class DesktopServices
{
    public DesktopServices(
        ShellViewModel shell,
        IAppSettings settings,
        IPipelineEventIngress ingress,
        SingleInstanceLock singleInstance,
        SessionRuntime runtime,
        DirectoryInitializer directories,
        ModelIntegrityProbe probe,
        IAppUpdater updater,
        IAutostart autostart,
        SettingsViewModel settingsView,
        string userDataDirectory)
    {
        Shell = shell;
        Settings = settings;
        Ingress = ingress;
        SingleInstance = singleInstance;
        Runtime = runtime;
        Directories = directories;
        Probe = probe;
        Updater = updater;
        Autostart = autostart;
        SettingsView = settingsView;
        UserDataDirectory = userDataDirectory;
    }

    public ShellViewModel Shell { get; }

    public IAppSettings Settings { get; }

    public IPipelineEventIngress Ingress { get; }

    public SingleInstanceLock SingleInstance { get; }

    public SessionRuntime Runtime { get; }

    public DirectoryInitializer Directories { get; }

    public ModelIntegrityProbe Probe { get; }

    public IAppUpdater Updater { get; }

    public IAutostart Autostart { get; }

    public SettingsViewModel SettingsView { get; }

    public string UserDataDirectory { get; }
}
