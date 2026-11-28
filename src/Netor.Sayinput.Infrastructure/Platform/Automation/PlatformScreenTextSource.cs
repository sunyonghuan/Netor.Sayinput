using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Platform.Automation;

/// <summary>按当前系统选择前台文字读取。任何失败都变成空串。</summary>
public static class PlatformScreenTextSource
{
    public static IScreenTextSource Create() => new ScreenTextSource();

    private sealed class ScreenTextSource : IScreenTextSource
    {
        public string ReadForegroundText(int nodeCap, int maxChars)
        {
            if (nodeCap < 1 || maxChars < 1)
            {
                return string.Empty;
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    return WindowsScreenText.Read(nodeCap, maxChars);
                }

                if (OperatingSystem.IsMacOS())
                {
                    return MacScreenText.Read(nodeCap, maxChars);
                }

                if (OperatingSystem.IsLinux())
                {
                    return LinuxScreenText.Read(nodeCap, maxChars);
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }

            return string.Empty;
        }
    }
}
