using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>远程会话立即降帧；普通会话要连续三帧变慢才降，连续八帧恢复才回到 16 毫秒。</summary>
[TestClass]
public sealed class FrameCadenceTests
{
    [TestMethod]
    public void Advance_UsesSlowInterval_OnRemoteSession()
    {
        var pace = FrameCadence.Full.Advance(remoteSession: true, frameMs: 1);

        Assert.AreEqual(FrameCadence.SlowMs, pace.IntervalMs);
    }

    [TestMethod]
    public void Advance_SlowsAfterThreeHeavyFrames()
    {
        var pace = FrameCadence.Full;
        pace = pace.Advance(false, 9);
        pace = pace.Advance(false, 9);
        Assert.AreEqual(FrameCadence.FastMs, pace.IntervalMs);

        pace = pace.Advance(false, 9);

        Assert.AreEqual(FrameCadence.SlowMs, pace.IntervalMs);
    }

    [TestMethod]
    public void Advance_ReturnsToFastInterval_AfterEightLightFrames()
    {
        var pace = new FrameCadence(FrameCadence.SlowMs, 3, 0);
        for (var i = 0; i < 7; i++)
        {
            pace = pace.Advance(false, 1);
            Assert.AreEqual(FrameCadence.SlowMs, pace.IntervalMs);
        }

        pace = pace.Advance(false, 1);

        Assert.AreEqual(FrameCadence.FastMs, pace.IntervalMs);
    }
}
