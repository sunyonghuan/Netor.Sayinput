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
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int index, nint newValue);
}
