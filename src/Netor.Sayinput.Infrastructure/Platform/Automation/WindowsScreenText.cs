using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Platform.Automation;

/// <summary>用 UIAutomationCore 读取焦点或前台窗口。不读取本进程，也不读取密码值。</summary>
internal static class WindowsScreenText
{
    private const int ProcessIdProperty = 30002;
    private const int NameProperty = 30005;
    private const int PasswordProperty = 30019;
    private const int ValueProperty = 30045;
    private const int FirstChild = 3;
    private const int NextSibling = 1;

    public static string Read(int nodeCap, int maxChars)
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        var root = OpenRoot();
        if (root == 0)
        {
            return string.Empty;
        }

        return Walk(root, nodeCap, maxChars);
    }

    private static nint OpenRoot()
    {
        var focused = FromFocus();
        if (focused != 0 && !IsCurrentProcess(focused))
        {
            return focused;
        }

        Release(focused);
        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return 0;
        }

        _ = GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return 0;
        }

        return FromHandle(hwnd);
    }

    private static nint FromFocus()
    {
        if (UiaNodeFromFocus(0, out var node, 0) < 0)
        {
            Release(node);
            return 0;
        }

        return node;
    }

    private static nint FromHandle(nint hwnd)
    {
        if (UiaNodeFromHandle(hwnd, out var node) < 0)
        {
            Release(node);
            return 0;
        }

        return node;
    }

    private static bool IsCurrentProcess(nint node)
    {
        if (!TryRead(node, ProcessIdProperty, out var value))
        {
            return false;
        }

        try
        {
            return value.Vt is 3 or 19 && value.Int32 == Environment.ProcessId;
        }
        finally
        {
            VariantClear(ref value);
        }
    }

    private static string Walk(nint root, int nodeCap, int maxChars)
    {
        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<nint>();
        pending.Enqueue(root);
        var visited = 0;
        var length = 0;
        while (pending.Count > 0 && visited < nodeCap && length < maxChars)
        {
            var node = pending.Dequeue();
            visited++;
            try
            {
                var password = ReadBool(node, PasswordProperty);
                Add(lines, seen, ref length, maxChars, ReadString(node, NameProperty));
                if (!password)
                {
                    Add(lines, seen, ref length, maxChars, ReadString(node, ValueProperty));
                }

                if (visited >= nodeCap || length >= maxChars)
                {
                    continue;
                }

                var child = Navigate(node, FirstChild);
                while (child != 0 && visited + pending.Count < nodeCap)
                {
                    pending.Enqueue(child);
                    child = Navigate(child, NextSibling);
                }

                Release(child);
            }
            finally
            {
                Release(node);
            }
        }

        while (pending.Count > 0)
        {
            Release(pending.Dequeue());
        }

        return string.Join('\n', lines);
    }

    private static void Add(List<string> lines, HashSet<string> seen, ref int length, int maxChars, string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || length >= maxChars)
        {
            return;
        }

        text = text.Trim();
        if (text.Length < 2 || !seen.Add(text))
        {
            return;
        }

        var room = maxChars - length;
        if (room <= 0)
        {
            return;
        }

        if (text.Length > room)
        {
            text = text[..room];
        }

        lines.Add(text);
        length += text.Length + 1;
    }

    private static string? ReadString(nint node, int propertyId)
    {
        if (!TryRead(node, propertyId, out var value))
        {
            return null;
        }

        try
        {
            return value.Vt == 8 && value.Pointer != 0
                ? Marshal.PtrToStringBSTR(value.Pointer)
                : null;
        }
        finally
        {
            VariantClear(ref value);
        }
    }

    private static bool ReadBool(nint node, int propertyId)
    {
        if (!TryRead(node, propertyId, out var value))
        {
            return false;
        }

        try
        {
            return value.Vt == 11 && value.Int16 != 0;
        }
        finally
        {
            VariantClear(ref value);
        }
    }

    private static bool TryRead(nint node, int propertyId, out Variant value)
    {
        value = default;
        if (UiaGetPropertyValue(node, propertyId, ref value) < 0)
        {
            VariantClear(ref value);
            return false;
        }

        return true;
    }

    private static nint Navigate(nint node, int direction)
    {
        if (UiaNavigate(node, direction, 0, 0, 0, out var target) < 0)
        {
            Release(target);
            return 0;
        }

        return target;
    }

    private static void Release(nint node)
    {
        if (node != 0)
        {
            _ = UiaNodeRelease(node);
        }
    }

    /// <summary>
    /// x64 上原生 VARIANT 是 24 字节。16 字节时 UiaGetPropertyValue 会写穿调用栈，进程以访问冲突退出。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)]
        public ushort Vt;

        [FieldOffset(8)]
        public nint Pointer;

        [FieldOffset(8)]
        public short Int16;

        [FieldOffset(8)]
        public int Int32;
    }
    internal static int NativeVariantBytes => Marshal.SizeOf<Variant>();

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaNodeFromFocus(nint request, out nint node, nint requestedData);

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaNodeFromHandle(nint hwnd, out nint node);

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaNodeRelease(nint node);

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaGetPropertyValue(nint node, int propertyId, ref Variant value);

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaNavigate(nint node, int direction, nint condition, nint request, nint requestedData, out nint target);

    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(ref Variant value);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
