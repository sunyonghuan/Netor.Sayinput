using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 面板与胶囊的显隐判据。回归背景：语音唤醒模式下 Listening 是常驻态，
/// 一旦被算作「正在采集」，面板就会从开机起永久占屏并顶掉胶囊，
/// 而胶囊是打开设置与退出的入口，于是用户看到的是「面板关不掉 + 退不出」。
/// </summary>
[TestClass]
public sealed class PanelVisibilityTests
{
    [TestMethod]
    public void 常驻聆听不弹面板()
    {
        // 语音唤醒下 Listening 不算采集：没有内容、没有失败提示时面板必须保持隐藏。
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: false, hasContent: false, capturing: false, hasFailure: false),
            "常驻聆听不该让面板常显");
    }

    [TestMethod]
    public void 缓冲有内容时显示面板()
    {
        Assert.IsTrue(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: false, hasContent: true, capturing: false, hasFailure: false));
    }

    [TestMethod]
    public void 一次采集过程显示面板()
    {
        Assert.IsTrue(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: false, hasContent: false, capturing: true, hasFailure: false));
    }

    [TestMethod]
    public void 转写失败提示也显示面板()
    {
        Assert.IsTrue(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: false, hasContent: false, capturing: false, hasFailure: true),
            "失败原因必须看得见，否则用户以为程序没反应");
    }

    [TestMethod]
    public void 用户收起后不再显示()
    {
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: true, hasContent: true, capturing: true, hasFailure: true));
    }

    [TestMethod]
    public void 关闭面板开关后不显示()
    {
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(panelEnabled: false, dismissed: false, hasContent: true, capturing: true, hasFailure: true));
    }

    [TestMethod]
    public void 面板不显示时胶囊必须可见()
    {
        // 胶囊是唯一能主动打开设置与退出的入口，面板一收起就必须回来。
        Assert.IsTrue(PanelVisibility.ShouldShowCapsule(overlayEnabled: true, panelVisible: false));
        Assert.IsFalse(PanelVisibility.ShouldShowCapsule(overlayEnabled: true, panelVisible: true));
        Assert.IsFalse(PanelVisibility.ShouldShowCapsule(overlayEnabled: false, panelVisible: false));
    }
}
