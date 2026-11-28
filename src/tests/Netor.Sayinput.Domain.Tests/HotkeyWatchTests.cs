using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class HotkeyWatchTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 28, 2, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void UnderLimit_DoesNotForce()
    {
        Assert.IsFalse(HotkeyWatch.ShouldForceEnd(true, At, At.AddSeconds(119), TimeSpan.FromSeconds(120)));
    }

    [TestMethod]
    public void AtLimit_Forces()
    {
        Assert.IsTrue(HotkeyWatch.ShouldForceEnd(true, At, At.AddSeconds(120), TimeSpan.FromSeconds(120)));
    }

    [TestMethod]
    public void Inactive_DoesNotForce()
    {
        Assert.IsFalse(HotkeyWatch.ShouldForceEnd(false, At, At.AddMinutes(5), TimeSpan.FromSeconds(120)));
    }

    [TestMethod]
    public void ShortLimit_UsesOneSecond()
    {
        Assert.IsFalse(HotkeyWatch.ShouldForceEnd(true, At, At.AddMilliseconds(500), TimeSpan.Zero));
        Assert.IsTrue(HotkeyWatch.ShouldForceEnd(true, At, At.AddSeconds(1), TimeSpan.Zero));
    }

    [TestMethod]
    public void PortalTrigger_DefaultChord()
    {
        Assert.AreEqual("<Alt><Super>", PortalTrigger.Format(["left windows", "left alt"]));
    }

    [TestMethod]
    public void PortalTrigger_DeduplicatesModifiers()
    {
        Assert.AreEqual("<Control><Super>a", PortalTrigger.Format(["right ctrl", "left windows", "A"]));
    }

    [TestMethod]
    public void CancelHold_KeepsKeysSoRepeatDoesNotRestart()
    {
        var tracker = new ChordTracker(["left windows", "left alt"]);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("left windows", true, At).Signal);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("left alt", true, At).Signal);

        var held = tracker.CancelHold(At.AddSeconds(120));

        Assert.AreEqual(120, held!.Value, 0.001);
        Assert.IsFalse(tracker.IsActive);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("left alt", true, At.AddSeconds(121)).Signal);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("left alt", false, At.AddSeconds(122)).Signal);
    }
}
