using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class ChordTrackerTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AllKeysDown_StartsOnce()
    {
        var tracker = new ChordTracker(["left windows", "left alt"]);

        Assert.AreEqual(ChordSignal.None, tracker.Observe("left windows", true, At).Signal);
        var started = tracker.Observe("left alt", true, At.AddMilliseconds(10));
        var repeat = tracker.Observe("left alt", true, At.AddMilliseconds(20));

        Assert.AreEqual(ChordSignal.Pressed, started.Signal);
        Assert.AreEqual(ChordSignal.None, repeat.Signal);
        Assert.IsTrue(tracker.IsActive);
    }

    [TestMethod]
    public void ReleasingEitherKey_Ends()
    {
        var tracker = new ChordTracker(["Left Windows", "Left Alt"]);
        tracker.Observe("left windows", true, At);
        tracker.Observe("left alt", true, At);
        var released = tracker.Observe("left windows", false, At.AddMilliseconds(500));
        var extra = tracker.Observe("left alt", false, At.AddMilliseconds(600));

        Assert.AreEqual(ChordSignal.Released, released.Signal);
        Assert.AreEqual(0.5, released.HeldSeconds, 0.0001);
        Assert.AreEqual(ChordSignal.None, extra.Signal);
        Assert.IsFalse(tracker.IsActive);
    }

    [TestMethod]
    public void PartialChord_DoesNotStart()
    {
        var tracker = new ChordTracker(["left windows", "left alt"]);

        Assert.AreEqual(ChordSignal.None, tracker.Observe("left alt", true, At).Signal);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("a", true, At).Signal);
        Assert.IsFalse(tracker.IsActive);
    }

    [TestMethod]
    public void FiveKeyChord_AndUnrelatedKey()
    {
        var tracker = new ChordTracker(["left ctrl", "left shift", "left alt", "left windows", "space"]);
        foreach (var key in new[] { "left ctrl", "left shift", "left alt", "left windows" })
        {
            Assert.AreEqual(ChordSignal.None, tracker.Observe(key, true, At).Signal);
        }

        Assert.AreEqual(ChordSignal.None, tracker.Observe("a", true, At).Signal);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("space", true, At.AddMilliseconds(5)).Signal);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("a", false, At.AddMilliseconds(6)).Signal);
        Assert.AreEqual(ChordSignal.Released, tracker.Observe("space", false, At.AddMilliseconds(40)).Signal);
    }

    [TestMethod]
    public void ReverseOrder_StillStarts()
    {
        var tracker = new ChordTracker(["left windows", "left alt"]);

        tracker.Observe("left alt", true, At);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("left windows", true, At).Signal);
    }

    [TestMethod]
    public void AfterRelease_CanStartAgain()
    {
        var tracker = new ChordTracker(["a"]);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("a", true, At).Signal);
        Assert.AreEqual(ChordSignal.Released, tracker.Observe("a", false, At.AddMilliseconds(10)).Signal);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("a", true, At.AddMilliseconds(20)).Signal);
    }

    [TestMethod]
    public void Aliases_MatchPlatformNames()
    {
        var tracker = new ChordTracker(["Left Command", "Left Option"]);

        tracker.Observe("left windows", true, At);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("left alt", true, At).Signal);
    }

    [TestMethod]
    public void DuplicateKeys_CountOnce()
    {
        var tracker = new ChordTracker(["left alt", "left alt"]);

        Assert.AreEqual(1, tracker.Count);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("left alt", true, At).Signal);
    }

    [TestMethod]
    public void EmptyChord_NeverStarts()
    {
        var tracker = new ChordTracker([]);

        Assert.AreEqual(0, tracker.Count);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("a", true, At).Signal);
    }

    [TestMethod]
    public void ReplaceWhileActive_ReturnsHeldSeconds()
    {
        var tracker = new ChordTracker(["a"]);
        tracker.Observe("a", true, At);

        var held = tracker.Replace(["b"], At.AddMilliseconds(250));

        Assert.AreEqual(0.25, held!.Value, 0.0001);
        Assert.IsFalse(tracker.IsActive);
        Assert.AreEqual(ChordSignal.None, tracker.Observe("a", true, At.AddMilliseconds(300)).Signal);
        Assert.AreEqual(ChordSignal.Pressed, tracker.Observe("b", true, At.AddMilliseconds(300)).Signal);
    }

    [TestMethod]
    public void KeyName_CollapsesSeparators()
    {
        Assert.AreEqual("left windows", KeyName.Canonical("  Left_Windows "));
        Assert.AreEqual("f5", KeyName.Canonical("F5"));
        Assert.AreEqual("a", KeyName.Canonical("A"));
    }
}
