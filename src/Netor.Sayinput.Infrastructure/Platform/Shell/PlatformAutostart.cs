using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

internal static class PlatformAutostart
{
    public static IAutostart Create() =>
        Create(
            OperatingSystem.IsWindows(),
            OperatingSystem.IsMacOS(),
            OperatingSystem.IsLinux(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            static () => Environment.ProcessPath ?? "",
            new ProcessCommandRunner());

    internal static IAutostart Create(
        bool windows,
        bool macOS,
        bool linux,
        string homeDirectory,
        Func<string> executable,
        ICommandRunner commands)
    {
        if (windows)
        {
            return new WindowsAutostart(commands, executable);
        }

        if (string.IsNullOrWhiteSpace(homeDirectory))
        {
            return new FixedAutostart(AutostartApplyResult.Fail("找不到用户目录，无法注册开机自启。"));
        }

        if (macOS)
        {
            return new FileAutostart(
                AutostartDocuments.LaunchAgentPath(homeDirectory),
                AutostartDocuments.LaunchAgent,
                executable);
        }

        if (linux)
        {
            return new FileAutostart(
                AutostartDocuments.DesktopEntryPath(homeDirectory),
                AutostartDocuments.DesktopEntry,
                executable);
        }

        return new FixedAutostart(AutostartApplyResult.Fail("当前系统没有开机自启实现。"));
    }
}

internal sealed class FixedAutostart : IAutostart
{
    private readonly AutostartApplyResult _whenEnabled;

    public FixedAutostart(AutostartApplyResult whenEnabled)
    {
        _whenEnabled = whenEnabled;
    }

    public AutostartApplyResult Apply(bool enabled) =>
        enabled ? _whenEnabled : AutostartApplyResult.Ok();
}
