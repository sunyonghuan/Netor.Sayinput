using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class PlaybackTests
{
    private readonly Clip _clip = PackageCodec.Defaults().Clips[0];

    [TestMethod]
    [DataRow(.25)]
    [DataRow(.5)]
    [DataRow(1.0)]
    [DataRow(2.0)]
    public void PlayToPeakThenPause_FreezesWeights(double speed)
    {
        var player = new Playback { Speed = speed };
        player.Start(_clip);
        player.Tick(405 / speed);
        Assert.AreEqual(.5f, player.Weight("wave"));
        player.Tick(405 / speed);
        player.Pause();
        player.Tick(8000);

        Assert.AreEqual(810, player.Milliseconds);
        Assert.AreEqual(1f, player.Weight("wave"));
        Assert.AreEqual(.65f, player.Weight("smile"));
    }

    [TestMethod]
    public void ResumeLoopsAndStopClearsTrial()
    {
        var player = new Playback { Loop = true };
        player.Seek(_clip, 2460);
        player.Resume();
        player.Tick(2460 * 4 + 810);
        Assert.AreEqual(810, player.Milliseconds);
        player.Preview["jaw"] = 1;
        player.Loop = false;
        player.Tick(1650);

        Assert.AreEqual(PlayState.Idle, player.State);
        Assert.AreEqual(0f, player.Weight("jaw"));
        Assert.AreEqual(0, player.Milliseconds);
    }

    [TestMethod]
    public void Interrupt_FadesPreviousMouthAndSeekingIsDeterministic()
    {
        var clips = PackageCodec.Defaults().Clips;
        var player = new Playback();
        player.Start(clips.Single(c => c.Id == "talk"));
        player.Tick(240);
        player.Start(clips.Single(c => c.Id == "listen"));
        Assert.IsGreaterThan(.5f, player.Weight("jaw"));
        player.Tick(200);
        Assert.AreEqual(0f, player.Weight("jaw"));
        player.Start(_clip);
        player.Seek(_clip, 0);
        Assert.AreEqual(0f, player.Weight("listen"));
    }

    [TestMethod]
    public void ReducedMotion_ManualPositionStillWorks()
    {
        var player = new Playback { Loop = true };
        player.Reduce(true);
        player.Start(_clip);
        player.Seek(_clip, 810);
        player.Resume();
        player.Tick(50);

        Assert.IsFalse(player.Loop);
        Assert.IsFalse(player.Running);
        Assert.AreEqual(810, player.Milliseconds);
    }

    [TestMethod]
    [DataRow(0, 0.0)]
    [DataRow(810, 1.01)]
    [DataRow(810, -0.1)]
    [DataRow(2461, .4)]
    [DataRow(820.3, .3)]
    public void InvalidKey_RejectsMalformedTrack(double time, double weight)
    {
        var bad = new Track("wave", [[0, 0], [time, weight], [2460, 0]]);
        Assert.Throws<InvalidDataException>(() => PackageRules.ValidateClip(_clip with { Tracks = [bad] }));
    }

    [TestMethod]
    public void UnknownOrDuplicateChannels_AreRejected()
    {
        Assert.Throws<InvalidDataException>(() => ClipSampler.SetKey(_clip, "dance", 520, .8));
        Assert.Throws<InvalidDataException>(() => PackageRules.ValidateClip(_clip with { Tracks = [.. _clip.Tracks, _clip.Tracks[0]] }));
    }

    [TestMethod]
    public void MoveAndResize_RejectCollisionsAndProtectEndpoints()
    {
        Assert.Throws<InvalidDataException>(() => ClipSampler.MoveKey(_clip, "wave", 810, 1500));
        Assert.Throws<InvalidDataException>(() => ClipSampler.MoveKey(_clip, "smile", 2460, null));
        Assert.Throws<InvalidDataException>(() => ClipSampler.Resize(_clip, 1500));
        var longer = ClipSampler.Resize(_clip, 3200);
        var moved = ClipSampler.MoveKey(longer, "wave", 810, 1110);

        Assert.AreEqual(1.0, ClipSampler.Sample(moved.Tracks[0], 1110));
        Assert.AreEqual(3200.0, moved.Tracks[1].Keys[^1][0]);
        Assert.AreEqual(810.0, _clip.Tracks[0].Keys[1][0]);
    }
}
