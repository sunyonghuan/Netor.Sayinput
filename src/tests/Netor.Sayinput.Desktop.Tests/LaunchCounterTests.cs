using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>前两次打开主界面，只有第一次出引导。旧标记视为已经弹过两次。</summary>
[TestClass]
public sealed class LaunchCounterTests
{
    [TestMethod]
    public void Begin_OpensMainTwice_AndGuideOnlyOnce()
    {
        var directory = NewDirectory();
        var first = LaunchCounter.Begin(directory);
        var second = LaunchCounter.Begin(directory);
        var third = LaunchCounter.Begin(directory);

        Assert.IsTrue(first.ShowGuide);
        Assert.IsTrue(first.OpenMain);
        Assert.IsFalse(second.ShowGuide);
        Assert.IsTrue(second.OpenMain);
        Assert.IsFalse(third.ShowGuide);
        Assert.IsFalse(third.OpenMain);
        Assert.AreEqual("3", File.ReadAllText(Path.Combine(directory, ".launch-count")).Trim());
    }

    [TestMethod]
    public void Begin_TreatsLegacyFlagAsAlreadyShown()
    {
        var directory = NewDirectory();
        File.WriteAllText(Path.Combine(directory, ".first-run-complete"), "shown");

        var plan = LaunchCounter.Begin(directory);

        Assert.IsFalse(plan.ShowGuide);
        Assert.IsFalse(plan.OpenMain);
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sayinput-launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
