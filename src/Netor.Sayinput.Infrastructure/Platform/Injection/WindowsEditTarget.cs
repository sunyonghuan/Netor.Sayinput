using System.Runtime.InteropServices;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

internal readonly record struct WindowsEditTarget(nint Root, uint Process, uint Thread, nint Focus)
{
    internal static WindowsEditTarget Capture(nint root)
    {
        var thread = GetWindowThreadProcessId(root, out var process);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var focus = thread != 0 && GetGUIThreadInfo(thread, ref info) && info.Active == root
            ? info.Focus : 0;
        return new(root, process, thread, focus);
    }

    internal bool IsSelf => Process == Environment.ProcessId ||
        (Focus != 0 && GetWindowThreadProcessId(Focus, out var pid) != 0 && pid == Environment.ProcessId);

    internal bool IsCurrent => GetForegroundWindow() == Root && Capture(Root) == this;

    internal bool IsKnownPassword()
    {
        if (Focus == 0) return false;
        var name = new StringBuilder(64);
        if (GetClassName(Focus, name, name.Capacity) == 0) return false;
        var className = name.ToString();
        if (!className.Equals("Edit", StringComparison.OrdinalIgnoreCase) &&
            !className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return false;
        const int passwordStyle = 0x20;
        const uint getPasswordChar = 0xD2;
        return (GetWindowLong(Focus, -16) & passwordStyle) != 0 ||
            (SendMessageTimeoutW(Focus, getPasswordChar, 0, 0, 0x23, 25, out var mask) != 0 && mask != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
}
