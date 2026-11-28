namespace Netor.Sayinput.Desktop.Shell;

/// <summary>首启引导只看一个标记文件，不代表模型已经可用。</summary>
public static class FirstRunFlag
{
    public static bool ShouldShow(string userDataDirectory) =>
        !File.Exists(Path.Combine(userDataDirectory, ".first-run-complete"));

    public static void MarkShown(string userDataDirectory)
    {
        Directory.CreateDirectory(userDataDirectory);
        File.WriteAllText(Path.Combine(userDataDirectory, ".first-run-complete"), "shown");
    }
}
