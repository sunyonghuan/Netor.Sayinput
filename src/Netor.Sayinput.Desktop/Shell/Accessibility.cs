using System.Runtime.InteropServices;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>读取系统高对比、动画开关和远程会话。非 Windows 视为未开启。</summary>
internal static partial class Accessibility
{
    private static long _cachedAt = long.MinValue;
    private static bool _highContrast;
    private static bool _animationsDisabled;
    private static bool _remote;

    public static bool HighContrast => Read().HighContrast;

    public static bool SystemAnimationsDisabled => Read().AnimationsDisabled;

    public static bool RemoteSession => Read().Remote;

    private static (bool HighContrast, bool AnimationsDisabled, bool Remote) Read()
    {
        var now = Environment.TickCount64;
        if (now - _cachedAt < 500)
        {
            return (_highContrast, _animationsDisabled, _remote);
        }

        _cachedAt = now;
        _highContrast = QueryHighContrast();
        _animationsDisabled = QueryAnimationsDisabled();
        _remote = QueryRemote();
        return (_highContrast, _animationsDisabled, _remote);
    }

    private static bool QueryHighContrast()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var data = new HighContrastData { Size = (uint)Marshal.SizeOf<HighContrastData>() };
        return GetHighContrast(0x0042, data.Size, ref data, 0) != 0 && (data.Flags & 1) != 0;
    }

    private static bool QueryAnimationsDisabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var enabled = 1;
        return GetInt(0x1042, 0, ref enabled, 0) != 0 && enabled == 0;
    }

    private static bool QueryRemote()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return GetSystemMetrics(0x1000) != 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int GetHighContrast(uint action, uint param, ref HighContrastData data, uint ini);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int GetInt(uint action, uint param, ref int value, uint ini);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastData
    {
        public uint Size;
        public uint Flags;
        public nint Scheme;
    }
}
