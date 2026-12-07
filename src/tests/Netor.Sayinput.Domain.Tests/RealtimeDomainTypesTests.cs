using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 实时语音会话领域类型测试：验证 Realtime/ 下枚举契约、record 值语义、
/// 会话参数默认值与七个下行事件的基类归属及 SessionId 传递。
/// </summary>
[TestClass]
public sealed class RealtimeDomainTypesTests
{
    /// <summary>会话代次凭据样例：32 位小写十六进制。</summary>
    private const string SessionId = "0123456789abcdef0123456789abcdef";

    // ---------- 枚举契约 ----------

    [TestMethod]
    public void AssistantMode_ShouldHaveExactlyTwoMembers()
    {
        var values = Enum.GetValues<AssistantMode>();
        Assert.AreEqual(2, values.Length, "AssistantMode 只允许听写与助理两种模式");
        CollectionAssert.AreEquivalent(
            new[] { "Dictation", "Assistant" },
            Enum.GetNames<AssistantMode>(),
            "AssistantMode 成员名必须与契约一致");
    }

    [TestMethod]
    public void AssistantCallState_ShouldHaveExactlySixMembers()
    {
        var values = Enum.GetValues<AssistantCallState>();
        Assert.AreEqual(6, values.Length, "AssistantCallState 必须覆盖六个生命周期阶段");
        CollectionAssert.AreEquivalent(
            new[] { "Idle", "Connecting", "Active", "Interrupting", "HangingUp", "Failed" },
            Enum.GetNames<AssistantCallState>(),
            "AssistantCallState 成员名必须与契约一致");
    }

    [TestMethod]
    public void AssistantAudioDirection_ShouldHaveExactlyFourMembers()
    {
        var values = Enum.GetValues<AssistantAudioDirection>();
        Assert.AreEqual(4, values.Length, "AssistantAudioDirection 必须覆盖四种音频方向");
        CollectionAssert.AreEquivalent(
            new[] { "None", "Input", "Output", "Duplex" },
            Enum.GetNames<AssistantAudioDirection>(),
            "AssistantAudioDirection 成员名必须与契约一致");
    }

    // ---------- AssistantCaption 值语义 ----------

    [TestMethod]
    public void AssistantCaption_SameValues_ShouldBeEqual()
    {
        var at = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
        var left = new AssistantCaption(SessionId, "r00000001", "t00000001", "你好", false, at);
        var right = new AssistantCaption(SessionId, "r00000001", "t00000001", "你好", false, at);

        Assert.AreEqual(left, right, "record 各成员相同时必须值相等");
        Assert.IsTrue(left == right, "record 相等运算符必须与值相等一致");
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode(), "值相等时哈希码必须相同");
    }

    [TestMethod]
    public void AssistantCaption_WithChangedText_ShouldNotBeEqual()
    {
        var at = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
        var original = new AssistantCaption(SessionId, "r00000001", "t00000001", "你好", false, at);
        var changed = original with { Text = "你好，世界" };

        Assert.AreNotEqual(original, changed, "with 修改 Text 后必须不再相等");
        Assert.AreEqual(original.SessionId, changed.SessionId, "with 只改 Text，其余成员保持不变");
        Assert.AreEqual(original.TurnId, changed.TurnId, "with 只改 Text，TurnId 保持不变");
    }

    // ---------- RealtimeSessionOptions 默认值 ----------

    [TestMethod]
    public void RealtimeSessionOptions_Defaults_ShouldMatchContract()
    {
        var options = new RealtimeSessionOptions(
            ProviderId: "test-provider",
            Model: "test-model",
            VoiceId: "test-voice",
            Tools: [],
            HangUpTimeout: TimeSpan.FromSeconds(30));

        Assert.IsTrue(options.OutputEnabled, "默认必须允许模型输出语音");
        Assert.AreEqual(16000, options.InputSampleRate, "上行采样率默认 16000 Hz");
        Assert.AreEqual(24000, options.OutputSampleRate, "下行采样率默认 24000 Hz");
    }

    // ---------- 七个下行事件：基类归属与 SessionId 传递 ----------

    [TestMethod]
    public void RealtimeCaptionEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var caption = new AssistantCaption(
            SessionId, "r00000001", "t00000001", "字幕", true,
            new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8)));
        var evt = new RealtimeCaptionEvent(SessionId, caption);

        Assert.IsTrue(evt is RealtimeEvent, "字幕事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreSame(caption, evt.Caption, "Caption 必须原样引用");
    }

    [TestMethod]
    public void RealtimeClosedEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var evt = new RealtimeClosedEvent(SessionId, "completed");

        Assert.IsTrue(evt is RealtimeEvent, "关闭事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual("completed", evt.Reason, "关闭原因必须原样保留");
    }

    [TestMethod]
    public void RealtimeFailedEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var evt = new RealtimeFailedEvent(SessionId, "2001", "连接失败", Fatal: true);

        Assert.IsTrue(evt is RealtimeEvent, "失败事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual("2001", evt.Code, "错误码必须原样保留");
        Assert.IsTrue(evt.Fatal, "Fatal 标记必须原样保留");
    }

    [TestMethod]
    public void RealtimeOutputAudioEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var chunk = new AssistantAudioChunk(
            SessionId, "r00000001", "t00000001",
            Pcm: new byte[960], SampleRate: 24000, ChunkId: 0);
        var evt = new RealtimeOutputAudioEvent(SessionId, chunk);

        Assert.IsTrue(evt is RealtimeEvent, "下行音频事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual(960, evt.Chunk.Pcm.Length, "PCM 片段长度必须原样保留（20 ms / 960 字节）");
    }

    [TestMethod]
    public void RealtimeOutputInterruptedEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var evt = new RealtimeOutputInterruptedEvent(SessionId, "r00000001", "t00000001", Reason: "userSpeech");

        Assert.IsTrue(evt is RealtimeEvent, "输出打断事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual("userSpeech", evt.Reason, "打断原因必须原样保留");
    }

    [TestMethod]
    public void RealtimeResponseDoneEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var evt = new RealtimeResponseDoneEvent(SessionId, "r00000001", Status: "completed");

        Assert.IsTrue(evt is RealtimeEvent, "回复完成事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual("completed", evt.Status, "回复结束状态必须原样保留");
    }

    [TestMethod]
    public void RealtimeToolCallEvent_ShouldBeRealtimeEventWithSessionId()
    {
        var call = new AssistantToolCall(SessionId, "r00000001", "call-001", "create_reminder", "{}");
        var evt = new RealtimeToolCallEvent(SessionId, call);

        Assert.IsTrue(evt is RealtimeEvent, "工具调用事件必须继承 RealtimeEvent");
        Assert.AreEqual(SessionId, evt.SessionId, "SessionId 必须原样传递");
        Assert.AreEqual("call-001", evt.Call.CallId, "CallId 必须原样保留，供去重与结果绑定");
    }
}