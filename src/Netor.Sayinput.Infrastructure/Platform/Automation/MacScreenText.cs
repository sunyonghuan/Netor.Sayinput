using System.Runtime.InteropServices;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Automation;

/// <summary>用 Accessibility 读取 macOS 焦点窗口。无权限时返回空串。</summary>
internal static partial class MacScreenText
{
    private const uint Utf8 = 0x08000100;

    public static string Read(int nodeCap, int maxChars)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return string.Empty;
        }

        var system = AXUIElementCreateSystemWide();
        if (system == 0 || !TryCopy(system, "AXFocusedApplication", out var application))
        {
            Release(system);
            return string.Empty;
        }

        Release(system);
        if (!TryCopy(application, "AXFocusedWindow", out var window))
        {
            Release(application);
            return string.Empty;
        }

        Release(application);
        return Walk(window, nodeCap, maxChars);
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
            var element = pending.Dequeue();
            visited++;
            try
            {
                var secret = CopyString(element, "AXRole") == "AXSecureTextField";
                Add(lines, seen, ref length, maxChars, CopyString(element, "AXTitle"));
                Add(lines, seen, ref length, maxChars, CopyString(element, "AXDescription"));
                if (!secret)
                {
                    Add(lines, seen, ref length, maxChars, CopyString(element, "AXValue"));
                }

                EnqueueChildren(element, pending, nodeCap, visited);
            }
            finally
            {
                Release(element);
            }
        }

        while (pending.Count > 0)
        {
            Release(pending.Dequeue());
        }

        return string.Join('\n', lines);
    }

    private static void EnqueueChildren(nint element, Queue<nint> pending, int nodeCap, int visited)
    {
        if (!TryCopy(element, "AXChildren", out var children))
        {
            return;
        }

        try
        {
            if (CFGetTypeID(children) != CFArrayGetTypeID())
            {
                return;
            }

            var count = CFArrayGetCount(children);
            for (nint index = 0; index < count && visited + pending.Count < nodeCap; index++)
            {
                var item = CFArrayGetValueAtIndex(children, index);
                if (item == 0)
                {
                    continue;
                }

                _ = CFRetain(item);
                pending.Enqueue(item);
            }
        }
        finally
        {
            Release(children);
        }
    }

    private static string? CopyString(nint element, string attribute)
    {
        if (!TryCopy(element, attribute, out var value))
        {
            return null;
        }

        try
        {
            return AsString(value);
        }
        finally
        {
            Release(value);
        }
    }

    private static bool TryCopy(nint element, string attribute, out nint value)
    {
        value = 0;
        var name = CFStringCreateWithCString(0, attribute, Utf8);
        if (name == 0)
        {
            return false;
        }

        try
        {
            return AXUIElementCopyAttributeValue(element, name, out value) == 0 && value != 0;
        }
        finally
        {
            Release(name);
        }
    }

    private static string? AsString(nint value)
    {
        if (CFGetTypeID(value) != CFStringGetTypeID())
        {
            return null;
        }

        var buffer = new byte[1024];
        unsafe
        {
            fixed (byte* pointer = buffer)
            {
                if (CFStringGetCString(value, pointer, buffer.Length, Utf8) == 0)
                {
                    return null;
                }
            }
        }

        var end = Array.IndexOf(buffer, (byte)0);
        var text = Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end).Trim();
        return text.Length == 0 ? null : text;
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

    private static void Release(nint value)
    {
        if (value != 0)
        {
            CFRelease(value);
        }
    }

    [LibraryImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")]
    private static partial nint AXUIElementCreateSystemWide();

    [LibraryImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")]
    private static partial int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nuint CFGetTypeID(nint value);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nuint CFStringGetTypeID();

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nuint CFArrayGetTypeID();

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFArrayGetCount(nint array);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static unsafe partial byte CFStringGetCString(nint value, byte* buffer, nint size, uint encoding);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFRetain(nint value);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint value);
}
