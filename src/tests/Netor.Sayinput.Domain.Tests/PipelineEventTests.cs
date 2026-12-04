using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class PipelineEventTests
{
    [TestMethod]
    public void AppStateSnapshot_UsesContractDefaults()
    {
        var snapshot = new AppStateSnapshot();

        Assert.AreEqual(AppState.Bootstrapping, snapshot.Status);
        Assert.AreEqual(0, snapshot.Levels.Count);
        Assert.IsTrue(snapshot.Panel.IsEmpty);
        Assert.AreSame(RuntimeReport.Ready, snapshot.Runtime);
        Assert.IsFalse(snapshot.IsSpeaking);
        Assert.IsFalse(snapshot.IsModelLoaded);
        Assert.IsFalse(snapshot.IsLlmBusy);
    }

    [TestMethod]
    public void WarningRaisedEvent_UpdatesWarningWithoutChangingOtherSnapshotState()
    {
        var snapshot = new AppStateSnapshot
        {
            Status = AppState.Injecting,
            IsSpeaking = true,
            Panel = new PanelSnapshot { Frozen = "keep" },
        };
        var at = DateTimeOffset.Parse("2026-11-27T12:00:00+00:00");
        var evt = new WarningRaisedEvent("clipboard warning", TimeSpan.FromSeconds(5), "request")
        {
            At = at,
        };

        var updated = evt.Apply(snapshot);

        Assert.AreEqual(AppState.Injecting, updated.Status);
        Assert.IsTrue(updated.IsSpeaking);
        Assert.AreSame(snapshot.Panel, updated.Panel);
        Assert.AreEqual("clipboard warning", updated.Warning?.Text);
        Assert.AreEqual(at.AddSeconds(5), updated.Warning?.ExpiresAt);
        Assert.AreEqual("keep", updated.Panel.Frozen);
    }

    [TestMethod]
    public void PipelineEvent_DefaultApply_PreservesSnapshot()
    {
        var snapshot = new AppStateSnapshot();
        Assert.AreSame(snapshot, new AppStartedEvent().Apply(snapshot));
    }

    [TestMethod]
    public void RuntimeCheckFailedEvent_MarksRuntimeMissing()
    {
        var missing = new MissingAsset("vad", "VAD", "缺少");
        var updated = new RuntimeCheckFailedEvent([missing]).Apply(new AppStateSnapshot());

        Assert.IsFalse(updated.Runtime.IsReady);
        Assert.AreSame(missing, Assert.ContainsSingle(updated.Runtime.Missing));
    }

    [TestMethod]
    public void RuntimeCheckPassedEvent_RestoresReadyRuntime()
    {
        var failed = new AppStateSnapshot
        {
            Runtime = new RuntimeReport(false, [new MissingAsset("vad", "VAD", "缺少")]),
        };

        var updated = new RuntimeCheckPassedEvent().Apply(failed);

        Assert.AreSame(RuntimeReport.Ready, updated.Runtime);
    }

    [TestMethod]
    public void PttEvents_ToggleSpeaking()
    {
        var pressed = new PttPressedEvent().Apply(new AppStateSnapshot());
        Assert.IsTrue(pressed.IsSpeaking);

        var released = new PttReleasedEvent(0.4).Apply(pressed);
        Assert.IsFalse(released.IsSpeaking);
    }

    /// <summary>
    /// 复制降级必须与「连复制都失败」分开：面板文案靠这个标记决定说「已复制，去粘贴」
    /// 还是说「没复制成功」。两者以前共用同一个 OutputFailure，只能笼统报发送失败。
    /// </summary>
    [TestMethod]
    public void InjectCopiedForManualPasteEvent_MarksClipboardHoldingText()
    {
        var updated = new InjectCopiedForManualPasteEvent("text", "req", InjectOutcome.SendInputFailed)
            .Apply(new AppStateSnapshot());

        Assert.IsTrue(updated.OutputCopiedToClipboard);
        Assert.AreEqual(InjectOutcome.SendInputFailed, updated.OutputFailure);
    }

    [TestMethod]
    public void InjectFailedEvent_WithoutCopiedOutcome_DoesNotClaimClipboard()
    {
        var failed = new InjectFailedEvent(InjectResult.NotDispatched(InjectOutcome.ClipboardFailed), "req")
            .Apply(new AppStateSnapshot());

        Assert.IsFalse(failed.OutputCopiedToClipboard);
        Assert.AreEqual(InjectOutcome.ClipboardFailed, failed.OutputFailure);
    }

    /// <summary>成功必须把上一次的「已复制」状态清掉，否则下一句失败时面板会错报上一句。</summary>
    [TestMethod]
    public void InjectSucceededEvent_ClearsFailureAndCopiedFlag()
    {
        var dirty = new AppStateSnapshot
        {
            OutputFailure = InjectOutcome.SendInputFailed,
            OutputCopiedToClipboard = true,
        };

        var updated = new InjectSucceededEvent("req").Apply(dirty);

        Assert.IsNull(updated.OutputFailure);
        Assert.IsFalse(updated.OutputCopiedToClipboard);
    }

    /// <summary>转写失败原因必须落到快照上，面板才有话可说（以前只进日志）。</summary>
    [TestMethod]
    public void TranscriptionFailedEvent_CarriesReasonAndDetail()
    {
        var failed = new TranscriptionFailedEvent("EngineError", "AsrInferenceException: 供应商未能返回识别文本。")
            .Apply(new AppStateSnapshot());

        Assert.AreEqual("EngineError", failed.TranscriptionFailure);
        var recovered = new TranscriptionSucceededEvent(
            new TranscriptionResult { Text = "好的" },
            new AudioSegment
            {
                Samples = new float[] { 0.1f },
                SampleRate = 16_000,
                CapturedAt = DateTimeOffset.UnixEpoch,
                VoicedSeconds = 0.2,
            })
            .Apply(failed);

        Assert.IsNull(recovered.TranscriptionFailure);
        Assert.IsNull(recovered.TranscriptionFailureDetail);
    }
}
