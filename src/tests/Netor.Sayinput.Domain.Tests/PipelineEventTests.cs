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

}
