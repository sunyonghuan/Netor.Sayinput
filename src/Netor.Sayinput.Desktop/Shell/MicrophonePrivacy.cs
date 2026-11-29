using System.Diagnostics;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>打开系统麦克风设置。打不开时返回短句，不抛到界面外。</summary>
internal static class MicrophonePrivacy
{
    public static string? TryOpen()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });
                return null;
            }

            if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone");
                return null;
            }

            return "当前系统不单独拦截麦克风。";
        }
        catch (Exception)
        {
            return "打不开系统麦克风设置。";
        }
    }
}
