using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Clipboard;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>按系统选择注入与剪贴板。非当前系统的实现仍可编译，但不会在这里被创建。</summary>
public static class PlatformInjection
{
    /// <summary>
    /// Linux 注入器同时持有 X11 与 Wayland 两条通道。Wayland 那条在首次注入时才会弹
    /// xdg-desktop-portal 的授权窗，因此这里不做任何预热：启动即弹窗会打断用户正在做的事。
    /// </summary>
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
