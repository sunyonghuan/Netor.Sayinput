using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal static class PlatformKeyEdgeSource
{
    public static IKeyEdgeSource Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsKeyHook();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacKeyHook();
        }

        if (OperatingSystem.IsLinux())
        {
            return LinuxKeySource.Create();
        }

        return new UnsupportedKeyEdgeSource(HotkeyAvailability.Unsupported, "当前系统没有全局热键实现");
    }
}

internal static class LinuxKeySource
{
    public static IKeyEdgeSource Create() =>
        Create(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), Environment.GetEnvironmentVariable("DISPLAY"));

    internal static IKeyEdgeSource Create(string? sessionType, string? display)
    {
        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase))
        {
            return new WaylandPortalKeySource();
        }

        if (string.IsNullOrWhiteSpace(display)
            && !string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase))
        {
            return new UnsupportedKeyEdgeSource(
                HotkeyAvailability.Unsupported,
                "未检测到 X11 显示，全局热键不可用。");
        }

        return new X11KeyPoll();
    }
}
