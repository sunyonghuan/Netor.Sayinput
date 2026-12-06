using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 开会话的准入判定（语音识别/策划/02 §6 不变量 7、8）。
/// <para>
/// 回归背景：唤醒路径也满足「Next == Listening」，于是 L2 把会话开在了没有封口时机的路径上，
/// VAD 段被持续 Hold，文本既不上屏也不落缓冲，用户看到的是彻底静默。
/// 这里的用例就是那条缺陷的防线：任何新增开会话的触发点，必须能指出对应的 Seal/Cancel 点。
/// </para>
/// </summary>
[TestClass]
public sealed class StreamingSessionGateTests
{
    [TestMethod]
    public void PressInSleeping_StartsSession()
    {
        // 按下进入 Listening：本次一定会有松手封口。
        Assert.IsTrue(StreamingSessionGate.ShouldStart(
            new PttPressedEvent(), WarmupSource.Ptt, AppState.Listening));
    }

    [TestMethod]
    public void PressWhileListening_StartsSession()
    {
        // Listening → Listening（模型已加载的按住）：仍有松手封口。
        Assert.IsTrue(StreamingSessionGate.ShouldStart(
            new PttPressedEvent(), WarmupSource.Ptt, AppState.Listening));
    }

    [TestMethod]
    public void PttWarmupCompleted_StartsSession()
    {
        // 预热结束后进 Listening，来源是 PTT：用户手还按着，松手才封口。
        Assert.IsTrue(StreamingSessionGate.ShouldStart(
            new WarmupCompletedEvent(1, 10), WarmupSource.Ptt, AppState.Listening));
    }

    [TestMethod]
    public void WakeWarmupCompleted_DoesNotStartSession()
    {
        // 唤醒态没有松手事件：开会话就永远封不了口，整轮回退整段转写。
        Assert.IsFalse(StreamingSessionGate.ShouldStart(
            new WarmupCompletedEvent(1, 10), WarmupSource.Wake, AppState.Listening));
    }

    [TestMethod]
    public void StartupWarmupCompleted_DoesNotStartSession()
    {
        Assert.IsFalse(StreamingSessionGate.ShouldStart(
            new WarmupCompletedEvent(1, 10), WarmupSource.Startup, AppState.Listening));
    }

    [TestMethod]
    public void EnteringTranscribing_DoesNotStartSession()
    {
        // 只有进入 Listening 才可能开会话：Transcribing 期间开会话会与在跑的转写抢同一段音频。
        Assert.IsFalse(StreamingSessionGate.ShouldStart(
            new SegmentReadyEvent(Segment()), WarmupSource.None, AppState.Transcribing));
    }

    [TestMethod]
    public void UnrelatedEvent_DoesNotStartSession()
    {
        Assert.IsFalse(StreamingSessionGate.ShouldStart(
            new WarningRaisedEvent("提示", TimeSpan.FromSeconds(3)), WarmupSource.Ptt, AppState.Listening));
    }

    [TestMethod]
    public void LanguageMapping_HonoursAutoInsteadOfHardcodingChinese()
    {
        // 写死 zh 会让设置里的语言选择变成假开关，供应商的 auto 语义也随之失效。
        Assert.AreEqual("auto", SpeechSessionOptions.NormalizeLanguage("Auto"));
        Assert.AreEqual("zh", SpeechSessionOptions.NormalizeLanguage("Chinese"));
        Assert.AreEqual("en", SpeechSessionOptions.NormalizeLanguage("English"));
        Assert.AreEqual("auto", SpeechSessionOptions.NormalizeLanguage("auto"));
        Assert.AreEqual("ja", SpeechSessionOptions.NormalizeLanguage("JA"));
        // 缺省仍是中文：老配置没有这个键时行为不变。
        Assert.AreEqual("zh", SpeechSessionOptions.NormalizeLanguage(null));
        Assert.AreEqual("zh", SpeechSessionOptions.NormalizeLanguage("   "));
    }

    private static AudioSegment Segment() => new()
    {
        Samples = new float[] { 0.1f },
        SampleRate = 16_000,
        CapturedAt = DateTimeOffset.UnixEpoch,
        VoicedSeconds = 0.2,
    };
}
