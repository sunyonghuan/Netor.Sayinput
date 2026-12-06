using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>Windows 上把悬浮窗标成工具窗且不激活。其他平台只靠 Avalonia 属性。</summary>
internal static partial class WindowChrome
{
    private const int ExtendedStyle = -20;
    private const nint NoActivate = 0x08000000;
    private const nint ToolWindow = 0x00000080;

    public static void ApplyFloating(Window window)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, ExtendedStyle);
        _ = SetWindowLongPtr(handle, ExtendedStyle, style | NoActivate | ToolWindow);

        // 改完扩展样式必须立刻把窗口压回置顶层，并带上 SWP_FRAMECHANGED 让新样式生效。
        // 少了这一步，系统在重算边框时会把 Z 序打回普通层，XAML 里的 Topmost="True" 就此作废，
        // 表现为「面板一出来在最前，点一下别的置顶窗口就被压住」。
        EnsureTopmost(window, frameChanged: true);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int index, nint newValue);
}
