using System.Globalization;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>启动次数。前两次自动打开主界面，只有第一次显示引导。</summary>
public static class LaunchCounter
{
    public readonly record struct LaunchPlan(bool ShowGuide, bool OpenMain);

    public static LaunchPlan Begin(string userDataDirectory)
    {
        var count = Read(userDataDirectory);
        try
        {
            AtomicFileWriter.WriteAllText(Path.Combine(userDataDirectory, ".launch-count"), Next(count).ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new LaunchPlan(count == 0, count < 2);
    }

    private static int Read(string userDataDirectory)
    {
        var path = Path.Combine(userDataDirectory, ".launch-count");
        try
        {
            if (File.Exists(path)
                && int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && count >= 0)
            {
                return count;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        return File.Exists(Path.Combine(userDataDirectory, ".first-run-complete")) ? 2 : 0;
    }

    private static int Next(int count) => count >= 1_000_000 ? count : count + 1;
}
