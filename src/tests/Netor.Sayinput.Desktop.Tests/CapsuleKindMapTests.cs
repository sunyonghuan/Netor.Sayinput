using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 胶囊形态与面板色调的判定表。
/// 这里锁住的是「哪个状态画成什么样」，任何新增状态都必须显式落到某个形态，
/// 不允许靠默认分支悄悄变成待机——那会让故障看起来像一切正常。
/// </summary>
[TestClass]
public sealed class CapsuleKindMapTests
{
    [TestMethod]
    public void 故障与降级都走失败形态()
    {
        Assert.AreEqual(CapsuleKind.Failed, Resolve(AppState.Faulted));
        Assert.AreEqual(CapsuleKind.Failed, Resolve(AppState.Degraded));
    }

    [TestMethod]
    public void 预热走预热形态()
    {
        Assert.AreEqual(CapsuleKind.Warming, Resolve(AppState.Warming));
    }

    [TestMethod]
    public void 三个处理态各自区分()
    {
        Assert.AreEqual(CapsuleKind.Transcribing, Resolve(AppState.Transcribing));
        Assert.AreEqual(CapsuleKind.Polishing, Resolve(AppState.Polishing));
        Assert.AreEqual(CapsuleKind.Injecting, Resolve(AppState.Injecting));
    }

    [TestMethod]
    public void 说话优先于就绪()
    {
        Assert.AreEqual(CapsuleKind.Listening, Resolve(AppState.Listening, speaking: true));
    }

    [TestMethod]
    public void 复制降级走告警而不是失败()
    {
        // 文本已经进剪贴板，用户手上确实有内容；红色会让人以为文字丢了。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: true,
            hasWarning: false,
            doneActive: false);

        Assert.AreEqual(CapsuleKind.Warn, kind);
        Assert.AreEqual(CapsuleTone.Warn, CapsuleKindMap.ToneOf(kind));
    }

    [TestMethod]
    public void 成功闪一下优先于就绪()
    {
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: true);

        Assert.AreEqual(CapsuleKind.Done, kind);
    }

    [TestMethod]
    public void 说话中不显示成功()
    {
        // 正在采集新一句时不该冒对勾，否则用户以为上一句刚发出去。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: true,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: true);

        Assert.AreEqual(CapsuleKind.Listening, kind);
    }

    [TestMethod]
    public void 就绪与休眠都是待机()
    {
        Assert.AreEqual(CapsuleKind.Idle, Resolve(AppState.Sleeping));
        Assert.AreEqual(CapsuleKind.Idle, Resolve(AppState.Listening, speaking: false));
        Assert.AreEqual(CapsuleKind.Idle, Resolve(AppState.Bootstrapping));
    }

    [TestMethod]
    public void 只有告警与失败换色相()
    {
        foreach (var kind in Enum.GetValues<CapsuleKind>())
        {
            var expected = kind switch
            {
                CapsuleKind.Warn => CapsuleTone.Warn,
                CapsuleKind.Failed => CapsuleTone.Failed,
                _ => CapsuleTone.Accent,
            };
            Assert.AreEqual(expected, CapsuleKindMap.ToneOf(kind), kind.ToString());
        }
    }

    [TestMethod]
    public void 面板色调_失败优先于告警()
    {
        Assert.AreEqual(
            PanelTone.Failed,
            PanelToneMap.Resolve(AppState.Listening, speaking: false, copied: true, hasWarning: true, hasFailure: true));
    }

    [TestMethod]
    public void 面板色调_说话是live_处理是busy()
    {
        Assert.AreEqual(
            PanelTone.Live,
            PanelToneMap.Resolve(AppState.Listening, speaking: true, copied: false, hasWarning: false, hasFailure: false));
        Assert.AreEqual(
            PanelTone.Busy,
            PanelToneMap.Resolve(AppState.Transcribing, speaking: false, copied: false, hasWarning: false, hasFailure: false));
        Assert.AreEqual(
            PanelTone.None,
            PanelToneMap.Resolve(AppState.Sleeping, speaking: false, copied: false, hasWarning: false, hasFailure: false));
    }

    [TestMethod]
    public void 已唤醒但没开口按聆听表现()
    {
        // 语音唤醒模式下没有 PTT 的按下动作，IsSpeaking 永远是 false。
        // 只认可 IsSpeaking 的话，说完唤醒词后胶囊还是待机圆环，
        // 面板也拿不到 live 色调，用户完全看不出「已经唤醒」。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: false,
            awake: true);

        Assert.AreEqual(CapsuleKind.Listening, kind);
    }

    [TestMethod]
    public void 未唤醒的常驻聆听仍是待机()
    {
        // 没唤醒时不能顺便画成聆听：那是可以持续几分钟的常驻态，
        // 圆环一直脉动会让人以为程序在录音。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: false,
            awake: false);

        Assert.AreEqual(CapsuleKind.Idle, kind);
    }

    [TestMethod]
    public void 待发送与聆听分开()
    {
        // 整理完成、文字还在缓冲里：胶囊用 Ready（圆环静态常亮、不脉动、不转弧）。
        // 两个形态共用的话，用户看不出「这句已经整理完、可以发了」。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: false,
            awake: false,
            hasFinal: true);

        Assert.AreEqual(CapsuleKind.Ready, kind);
        Assert.AreEqual(CapsuleTone.Accent, CapsuleKindMap.ToneOf(kind));
    }

    [TestMethod]
    public void 说话时不给待发送()
    {
        // 正在采集新一句，哪怕上一轮终稿还在缓冲里，也还是聆听形态。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: true,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: false,
            awake: false,
            hasFinal: true);

        Assert.AreEqual(CapsuleKind.Listening, kind);
    }

    [TestMethod]
    public void 告警优先于待发送()
    {
        // 复制降级、需要用户注意的警告先出告警色，不能被「有终稿」盖掉。
        var kind = CapsuleKindMap.Resolve(
            AppState.Listening,
            speaking: false,
            copiedToClipboard: true,
            hasWarning: false,
            doneActive: false,
            awake: false,
            hasFinal: true);

        Assert.AreEqual(CapsuleKind.Warn, kind);
    }

    [TestMethod]
    public void 处理中不给待发送()
    {
        foreach (var state in new[] { AppState.Transcribing, AppState.Polishing, AppState.Injecting })
        {
            var kind = CapsuleKindMap.Resolve(
                state,
                speaking: false,
                copiedToClipboard: false,
                hasWarning: false,
                doneActive: false,
                awake: false,
                hasFinal: true);

            Assert.AreNotEqual(CapsuleKind.Ready, kind, $"{state} 期间不该画成待发送");
        }
    }

    private static CapsuleKind Resolve(AppState state, bool speaking = false) =>
        CapsuleKindMap.Resolve(state, speaking, copiedToClipboard: false, hasWarning: false, doneActive: false);

    [TestMethod]
    public void 助手通话中主状态机休眠也按聆听表现()
    {
        // 助手通话由独立的助手状态机管理，主状态机全程停在 Sleeping；
        // 不传 assistantActive 时胶囊只能画待机，用户看不出通话是否真的建立。
        var kind = CapsuleKindMap.Resolve(
            AppState.Sleeping,
            speaking: false,
            copiedToClipboard: false,
            hasWarning: false,
            doneActive: false,
            awake: false,
            hasFinal: false,
            assistantActive: true);

        Assert.AreEqual(CapsuleKind.Listening, kind);
    }

    [TestMethod]
    public void 助手通话中不会压过故障与处理态()
    {
        // 故障、降级与三个处理态的优先级仍然高于助手通话：出错时不能被「在通话」伪装成正常。
        Assert.AreEqual(CapsuleKind.Failed, CapsuleKindMap.Resolve(
            AppState.Faulted, false, false, false, false, false, false, assistantActive: true));
        Assert.AreEqual(CapsuleKind.Transcribing, CapsuleKindMap.Resolve(
            AppState.Transcribing, false, false, false, false, false, false, assistantActive: true));
    }

    [TestMethod]
    public void 助手通话不改变既有默认路径()
    {
        // 有默认值，老调用方不受影响：Sleeping 且未传 assistantActive 仍是待机。
        Assert.AreEqual(CapsuleKind.Idle, Resolve(AppState.Sleeping));
        Assert.AreEqual(CapsuleKind.Idle, CapsuleKindMap.Resolve(
            AppState.Sleeping, false, false, false, false, false, false, assistantActive: false));
    }

}
