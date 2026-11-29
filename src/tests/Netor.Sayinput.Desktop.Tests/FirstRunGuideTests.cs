using Netor.Sayinput.Desktop.Dialogs;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>第一步可以打开麦克风设置，失败原因留在引导上。</summary>
[TestClass]
public sealed class FirstRunGuideTests
{
    [TestMethod]
    public void OpenMicrophone_ShowsFailure_WithoutLeavingStep()
    {
        var guide = new FirstRunGuide(() => { }, () => "打不开系统麦克风设置。");

        guide.OpenMicrophoneCommand.Execute(null);

        Assert.IsTrue(guide.ShowMicrophone);
        Assert.AreEqual("打不开系统麦克风设置。", guide.MicrophoneStatus);
        Assert.IsFalse(guide.ShowStep2);
    }

    [TestMethod]
    public void OpenMicrophone_Confirms_WhenSettingsOpen()
    {
        var guide = new FirstRunGuide(() => { }, () => null);

        guide.OpenMicrophoneCommand.Execute(null);

        Assert.AreEqual("已打开系统麦克风设置。", guide.MicrophoneStatus);
    }
}
