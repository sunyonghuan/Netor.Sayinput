using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Clipboard;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>按系统选择注入与剪贴板。非当前系统的实现仍可编译，但不会在这里被创建。</summary>
public static class PlatformInjection
{
    public static ITextInjector CreateInjector()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsTextInjector();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacTextInjector();
        }

        return new LinuxTextInjector();
    }

    public static IClipboardService CreateClipboard() =>
        OperatingSystem.IsWindows() ? new WindowsClipboardService() : new UnixClipboardService();
}
