using System.Diagnostics;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>等待旧进程退出，并拉起安装后的程序。不在这里替换文件。</summary>
public static class UpdateProcess
{
    public static void WaitForExit(int processId, TimeSpan timeout)
    {
        if (processId <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            process.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            // 进程已经退出。
        }
    }

    public static bool TryStart(string? executable, string arguments, out Process? process)
    {
        process = null;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return false;
        }

        process = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false,
        });
        return process is not null;
    }

    public static bool WaitForHealth(string healthPath, Process child, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(child);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(healthPath))
            {
                return true;
            }

            if (child.HasExited)
            {
                return false;
            }

            Thread.Sleep(200);
        }

        return File.Exists(healthPath);
    }
}
