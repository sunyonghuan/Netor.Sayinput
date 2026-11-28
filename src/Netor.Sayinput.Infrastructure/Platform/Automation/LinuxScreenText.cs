using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Platform.Automation;

/// <summary>Linux 先读 AT-SPI 名称，失败再读 X11 活动窗口标题。密码角色不取名称。</summary>
internal static partial class LinuxScreenText
{
    private const int FocusedState = 12;
    private const int ActiveState = 1;
    private const nuint WindowAtom = 33;

    public static string Read(int nodeCap, int maxChars)
    {
        if (!OperatingSystem.IsLinux())
        {
            return string.Empty;
        }

        var text = ReadAtspi(nodeCap, maxChars);
        return string.IsNullOrWhiteSpace(text) ? ReadX11Title(maxChars) : text;
    }

    private static string ReadAtspi(int nodeCap, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
        {
            return string.Empty;
        }

        if (!Atspi.TryPrepare(out var api))
        {
            return string.Empty;
        }

        var desktop = api.GetDesktop(0);
        if (desktop == 0)
        {
            return string.Empty;
        }

        try
        {
            var lines = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var length = 0;
            var count = Math.Max(0, api.GetChildCount(desktop));
            var visited = 1;
            for (var index = 0; index < count && visited < nodeCap && length < maxChars; index++)
            {
                var child = api.GetChild(desktop, index);
                if (child == 0)
                {
                    continue;
                }

                if (!api.HasState(child, FocusedState) && !api.HasState(child, ActiveState))
                {
                    api.Unref(child);
                    continue;
                }

                Walk(api, child, lines, seen, ref length, ref visited, nodeCap, maxChars);
            }

            return string.Join('\n', lines);
        }
        finally
        {
            api.Unref(desktop);
        }
    }

    private static void Walk(
        Atspi api,
        nint node,
        List<string> lines,
        HashSet<string> seen,
        ref int length,
        ref int visited,
        int nodeCap,
        int maxChars)
    {
        var pending = new Queue<nint>();
        pending.Enqueue(node);
        while (pending.Count > 0 && visited < nodeCap && length < maxChars)
        {
            var current = pending.Dequeue();
            visited++;
            try
            {
                if (!IsPassword(api, current))
                {
                    Add(lines, seen, ref length, maxChars, api.GetName(current));
                }

                var count = api.GetChildCount(current);
                for (var index = 0; index < count && visited + pending.Count < nodeCap; index++)
                {
                    var child = api.GetChild(current, index);
                    if (child != 0)
                    {
                        pending.Enqueue(child);
                    }
                }
            }
            finally
            {
                api.Unref(current);
            }
        }

        while (pending.Count > 0)
        {
            api.Unref(pending.Dequeue());
        }
    }

    private static bool IsPassword(Atspi api, nint node)
    {
        var role = api.GetRoleName(node);
        return role is not null && role.Contains("password", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadX11Title(int maxChars)
    {
        var display = XOpenDisplay(0);
        if (display == 0)
        {
            return string.Empty;
        }

        try
        {
            var root = XDefaultRootWindow(display);
            var active = XInternAtom(display, "_NET_ACTIVE_WINDOW", 1);
            if (active == 0)
            {
                return string.Empty;
            }

            if (XGetWindowProperty(display, root, active, 0, 1, 0, WindowAtom, out _, out _, out var items, out _, out var data) != 0
                || items == 0
                || data == 0)
            {
                if (data != 0)
                {
                    _ = XFree(data);
                }

                return string.Empty;
            }

            var window = (nuint)Marshal.ReadInt32(data);
            _ = XFree(data);
            if (window == 0 || XFetchName(display, window, out var name) == 0 || name == 0)
            {
                return string.Empty;
            }

            try
            {
                var text = Marshal.PtrToStringUTF8(name)?.Trim() ?? string.Empty;
                if (text.Length > maxChars)
                {
                    text = text[..maxChars];
                }

                return text;
            }
            finally
            {
                _ = XFree(name);
            }
        }
        finally
        {
            _ = XCloseDisplay(display);
        }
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
        if (text.Length > room)
        {
            text = text[..room];
        }

        lines.Add(text);
        length += text.Length + 1;
    }

    private sealed class Atspi
    {
        private readonly GetDesktopDelegate _getDesktop;
        private readonly GetChildCountDelegate _getChildCount;
        private readonly GetChildDelegate _getChild;
        private readonly GetTextDelegate _getName;
        private readonly GetTextDelegate _getRoleName;
        private readonly GetStateSetDelegate _getStateSet;
        private readonly StateContainsDelegate _stateContains;
        private readonly ReleaseDelegate _free;
        private readonly ReleaseDelegate _unref;

        private Atspi(
            GetDesktopDelegate getDesktop,
            GetChildCountDelegate getChildCount,
            GetChildDelegate getChild,
            GetTextDelegate getName,
            GetTextDelegate getRoleName,
            GetStateSetDelegate getStateSet,
            StateContainsDelegate stateContains,
            ReleaseDelegate free,
            ReleaseDelegate unref)
        {
            _getDesktop = getDesktop;
            _getChildCount = getChildCount;
            _getChild = getChild;
            _getName = getName;
            _getRoleName = getRoleName;
            _getStateSet = getStateSet;
            _stateContains = stateContains;
            _free = free;
            _unref = unref;
        }

        public static bool TryPrepare(out Atspi api)
        {
            api = null!;
            if (!NativeLibrary.TryLoad("libatspi.so.0", out var atspi)
                || !NativeLibrary.TryLoad("libglib-2.0.so.0", out var glib)
                || !NativeLibrary.TryLoad("libgobject-2.0.so.0", out var gobject))
            {
                return false;
            }

            if (!NativeLibrary.TryGetExport(atspi, "atspi_init", out var init)
                || !NativeLibrary.TryGetExport(atspi, "atspi_get_desktop", out var desktop)
                || !NativeLibrary.TryGetExport(atspi, "atspi_accessible_get_child_count", out var count)
                || !NativeLibrary.TryGetExport(atspi, "atspi_accessible_get_child_at_index", out var child)
                || !NativeLibrary.TryGetExport(atspi, "atspi_accessible_get_name", out var name)
                || !NativeLibrary.TryGetExport(atspi, "atspi_accessible_get_role_name", out var role)
                || !NativeLibrary.TryGetExport(atspi, "atspi_accessible_get_state_set", out var states)
                || !NativeLibrary.TryGetExport(atspi, "atspi_state_set_contains", out var contains)
                || !NativeLibrary.TryGetExport(glib, "g_free", out var free)
                || !NativeLibrary.TryGetExport(gobject, "g_object_unref", out var unref))
            {
                return false;
            }

            if (Marshal.GetDelegateForFunctionPointer<InitDelegate>(init)() < 0)
            {
                return false;
            }

            api = new Atspi(
                Marshal.GetDelegateForFunctionPointer<GetDesktopDelegate>(desktop),
                Marshal.GetDelegateForFunctionPointer<GetChildCountDelegate>(count),
                Marshal.GetDelegateForFunctionPointer<GetChildDelegate>(child),
                Marshal.GetDelegateForFunctionPointer<GetTextDelegate>(name),
                Marshal.GetDelegateForFunctionPointer<GetTextDelegate>(role),
                Marshal.GetDelegateForFunctionPointer<GetStateSetDelegate>(states),
                Marshal.GetDelegateForFunctionPointer<StateContainsDelegate>(contains),
                Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(free),
                Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(unref));
            return true;
        }

        public nint GetDesktop(int index) => _getDesktop(index);

        public int GetChildCount(nint node) => node == 0 ? 0 : Math.Max(0, _getChildCount(node, 0));

        public nint GetChild(nint node, int index) => node == 0 ? 0 : _getChild(node, index, 0);

        public string? GetName(nint node) => ReadText(_getName, node);

        public string? GetRoleName(nint node) => ReadText(_getRoleName, node);

        public bool HasState(nint node, int state)
        {
            if (node == 0)
            {
                return false;
            }

            var set = _getStateSet(node);
            if (set == 0)
            {
                return false;
            }

            try
            {
                return _stateContains(set, state) != 0;
            }
            finally
            {
                Unref(set);
            }
        }

        public void Unref(nint value)
        {
            if (value != 0)
            {
                _unref(value);
            }
        }

        private string? ReadText(GetTextDelegate read, nint node)
        {
            if (node == 0)
            {
                return null;
            }

            var pointer = read(node, 0);
            if (pointer == 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUTF8(pointer);
            }
            finally
            {
                _free(pointer);
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetDesktopDelegate(int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetChildCountDelegate(nint node, nint error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetChildDelegate(nint node, int index, nint error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetTextDelegate(nint node, nint error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetStateSetDelegate(nint node);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StateContainsDelegate(nint set, int state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ReleaseDelegate(nint value);

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial nuint XDefaultRootWindow(nint display);

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint XInternAtom(nint display, string name, int onlyIfExists);

    [LibraryImport("libX11.so.6")]
    private static partial int XGetWindowProperty(
        nint display,
        nuint window,
        nuint property,
        nint offset,
        nint length,
        int delete,
        nuint type,
        out nuint actualType,
        out int actualFormat,
        out nuint items,
        out nuint bytesAfter,
        out nint data);

    [LibraryImport("libX11.so.6")]
    private static partial int XFree(nint data);

    [LibraryImport("libX11.so.6")]
    private static partial int XFetchName(nint display, nuint window, out nint name);
}
