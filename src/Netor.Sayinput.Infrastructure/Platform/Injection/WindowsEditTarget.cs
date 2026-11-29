using System.Runtime.InteropServices;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

internal readonly record struct WindowsEditTarget(nint Root, uint Process, uint Thread, nint Focus)
{
    internal const int MaxChars = 8192;
    private const int PasswordStyle = 0x20, ReadOnlyStyle = 0x800;
    private const uint GetPasswordChar = 0xD2, GetSelection = 0xB0, GetText = 0xD;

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

    // Only the classic Unicode EDIT control has the text and selection semantics used below.
    internal bool CanRead(out bool password)
    {
        password = false;
        if (Focus == 0 || IsSelf || !IsCurrent || GetWindowThreadProcessId(Focus, out var pid) != Thread ||
            pid != Process || GetAncestor(Focus, 2) != Root)
            return false;
        var name = new StringBuilder(64);
        if (GetClassName(Focus, name, name.Capacity) == 0) return false;
        var className = name.ToString();
        bool classic = className.Equals("Edit", StringComparison.OrdinalIgnoreCase);
        if (!classic && !className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return false;
        int style = GetWindowLong(Focus, -16);
        if ((style & PasswordStyle) != 0) { password = true; return false; }
        if (style == 0 || !Message(GetPasswordChar, 0, 0, out var mask)) return false;
        password = mask != 0;
        return classic && !password && (style & ReadOnlyStyle) == 0 && IsWindowUnicode(Focus);
    }

    internal string? ExpectedAfterPaste(string paste)
    {
        if (paste.Length is 0 or > MaxChars || !CanRead(out _) ||
            !Message(GetSelection, 0, 0, out var selection)) return null;
        var before = ReadText();
        return before == null ? null : ExpectedText(before, (int)(selection & 0xffff),
            (int)((selection >> 16) & 0xffff), paste);
    }

    internal static string? ExpectedText(string before, int start, int end, string paste)
    {
        if (start < 0 || end < start || end > before.Length || before.Length > MaxChars ||
            paste.Length is 0 or > MaxChars || paste.Contains('\0') || before.Length - (end - start) + paste.Length > MaxChars)
            return null;
        var expected = string.Concat(before.AsSpan(0, start), paste.AsSpan(), before.AsSpan(end));
        return expected == before ? null : expected;
    }

    internal unsafe string? ReadText()
    {
        if (!CanRead(out _)) return null;
        // One extra character distinguishes a complete MaxChars value from a truncated prefix.
        var buffer = new char[MaxChars + 2];
        fixed (char* ptr = buffer)
        {
            if (!Message(GetText, (nuint)buffer.Length, (nint)ptr, out var count) || count > MaxChars || !IsCurrent)
                return null;
            return new string(buffer, 0, (int)count);
        }
    }

    private bool Message(uint msg, nuint wParam, nint lParam, out nuint result) =>
        SendMessageTimeoutW(Focus, msg, wParam, lParam, 0x23 /* BLOCK | ABORTIFHUNG | ERRORONEXIT */, 25, out result) != 0;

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
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowUnicode(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
}
