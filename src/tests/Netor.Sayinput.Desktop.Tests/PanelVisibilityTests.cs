using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 胶囊与面板的显隐判据。
/// <para>
/// 回归背景一：语音唤醒模式下 Listening 是常驻态，一旦被算作「正在采集」，
/// 面板就会从开机起永久占屏。所以面板判据里绝不能出现「Listening 就该显示」。
/// </para>
/// <para>
/// 回归背景二：以前胶囊与面板互斥，目的是防止面板顶掉胶囊后「打开设置和退出」的入口消失。
/// 现在面板长在胶囊上方、两者同时可见，互斥规则必须去掉，否则面板一出现胶囊就消失，
/// 圆环的说话态与预热态就再也看不到。
/// </para>
/// </summary>
[TestClass]
public sealed class PanelVisibilityTests
{
    [TestMethod]
    public void 常驻聆听不弹面板()
    {
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(panelEnabled: true, dismissed: false, hasContent: false, capturing: false, hasFailure: false),
            "常驻聆听不该让面板常显");
    }

    [TestMethod]
    public void 语音唤醒后弹面板()
    {
        // 用户说完唤醒词，必须有可见反馈：面板长出来就是「可以说话了」。
        Assert.IsTrue(
            PanelVisibility.ShouldShowPanel(
                panelEnabled: true,
                dismissed: false,
                hasContent: false,
                capturing: false,
                hasFailure: false,
                awake: true),
            "唤醒后必须弹面板，否则用户得不到任何回应");
    }

    [TestMethod]
    public void 唤醒后收起可以生效()
    {
        // 已唤醒期间用户主动收起，不能下一帧又被 awake 顶回来（由 _captureLatched 的上升沿机制负责复位）。
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(
                panelEnabled: true,
                dismissed: true,
                hasContent: false,
                capturing: false,
                hasFailure: false,
                awake: true));
    }

    [TestMethod]
    public void 未唤醒时音频常跑也不弹面板()
    {
        // 等唤醒词是 Sleeping，采集一直在跑但不在 Listening；这里用 awake:false 锁住。
        Assert.IsFalse(
            PanelVisibility.ShouldShowPanel(
                panelEnabled: true,
                dismissed: false,
                hasContent: false,
                capturing: false,
                hasFailure: false,
                awake: false),
            "不能因为采集在跑就把面板挂在屏幕上");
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
    public void 胶囊只看悬浮开关()
    {
        Assert.IsTrue(PanelVisibility.ShouldShowCapsule(overlayEnabled: true));
        Assert.IsFalse(PanelVisibility.ShouldShowCapsule(overlayEnabled: false));
    }

    // ---- 「已唤醒」判据：胶囊形态、面板色调、面板显隐三处共用 ----

    [TestMethod]
    public void 唤醒后且没开口才算已唤醒()
    {
        Assert.IsTrue(PanelVisibility.IsAwake(AppState.Listening, speaking: false, InputMode.VoiceWake));
    }

    [TestMethod]
    public void 等唤醒词不算已唤醒()
    {
        // 等待唤醒词是 Sleeping。若把它算成已唤醒，面板会从开机起永久占屏。
        Assert.IsFalse(PanelVisibility.IsAwake(AppState.Sleeping, speaking: false, InputMode.VoiceWake));
    }

    [TestMethod]
    public void 已开口就不算已唤醒()
    {
        // 开口后交给说话态（IsSpeaking）表达，否则两个信号会重叠。
        Assert.IsFalse(PanelVisibility.IsAwake(AppState.Listening, speaking: true, InputMode.VoiceWake));
    }

    [TestMethod]
    public void 按住说话模式下聆听不算已唤醒()
    {
        // PTT 模式的 Listening 就是按住说话，不能走唤醒分支。
        Assert.IsFalse(PanelVisibility.IsAwake(AppState.Listening, speaking: false, InputMode.PushToTalk));
    }

    [TestMethod]
    public void 处理中不算已唤醒()
    {
        foreach (var status in new[] { AppState.Transcribing, AppState.Polishing, AppState.Injecting, AppState.Warming })
        {
            Assert.IsFalse(
                PanelVisibility.IsAwake(status, speaking: false, InputMode.VoiceWake),
                $"{status} 不应被当成已唤醒");
        }
    }

    // ---- 助手通话：与语音唤醒并列的独立来源 ----

    [TestMethod]
    public void 助手通话中主状态机休眠也算已唤醒()
    {
        // 通话期间主状态机停在 Sleeping，三条语音唤醒判据永远不成立；
        // 胶囊与面板必须靠 assistantActive 这条独立输入看到「正在通话」。
        Assert.IsTrue(PanelVisibility.IsAwake(
            AppState.Sleeping, speaking: false, InputMode.PushToTalk, assistantActive: true));
    }

    [TestMethod]
    public void 助手通话与语音唤醒同时成立结果不变()
    {
        Assert.IsTrue(PanelVisibility.IsAwake(
            AppState.Listening, speaking: false, InputMode.VoiceWake, assistantActive: true));
    }

    [TestMethod]
    public void 未传助手通话标志时行为与原先一致()
    {
        // 默认值保证老调用方兼容：Sleeping 仍不算已唤醒，不会让面板从开机起常驻。
        Assert.IsFalse(PanelVisibility.IsAwake(AppState.Sleeping, speaking: false, InputMode.VoiceWake));
        Assert.IsFalse(PanelVisibility.IsAwake(AppState.Sleeping, speaking: false, InputMode.VoiceWake, assistantActive: false));
    }

}
