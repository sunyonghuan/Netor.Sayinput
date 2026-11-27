using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class AudioCaptureTests
{
    [TestMethod]
    public async Task Accept_WhenGateClosed_DropsBlock()
    {
        var source = new PushAudioSource();
        await using var capture = new AudioCapture(source, new AudioBlockQueue(4));
        await capture.StartAsync(CancellationToken.None);

        Assert.IsFalse(source.Push(Block(1)));
        Assert.AreEqual(0, capture.Queue.Count);
    }

    [TestMethod]
    public async Task Accept_WhenPttOpen_EnqueuesAndDropsOldest()
    {
        var source = new PushAudioSource();
        await using var capture = new AudioCapture(source, new AudioBlockQueue(1));
        capture.PttGate = true;
        await capture.StartAsync(CancellationToken.None);

        Assert.IsTrue(source.Push(Block(1)));
        Assert.IsTrue(source.Push(Block(2)));

        Assert.AreEqual(1, capture.DroppedCount);
        Assert.IsTrue(capture.Queue.TryRead(out var block));
        Assert.AreEqual(2, block.SampleRate);
    }

    [TestMethod]
    public async Task KeywordSpotting_AlsoAcceptsBlocks()
    {
        var source = new PushAudioSource();
        await using var capture = new AudioCapture(source, new AudioBlockQueue(2));
        capture.KeywordSpottingEnabled = true;
        await capture.StartAsync(CancellationToken.None);

        Assert.IsTrue(source.Push(Block(9)));
        Assert.AreEqual(1, capture.Queue.Count);
    }

    [TestMethod]
    public async Task SwitchDevice_WhileRunning_RestartsSourceWithNewId()
    {
        var source = new PushAudioSource();
        source.SetDevices(
        [
            new AudioDevice("default", "Default", true),
            new AudioDevice("mic-2", "Second", false),
        ]);
        await using var capture = new AudioCapture(source, new AudioBlockQueue(2), "default");
        await capture.StartAsync(CancellationToken.None);

        await capture.SwitchDeviceAsync("mic-2", CancellationToken.None);

        Assert.IsTrue(capture.IsRunning);
        Assert.AreEqual("mic-2", source.ActiveDeviceId);
        Assert.AreEqual(2, capture.EnumerateDevices().Count);
    }

    [TestMethod]
    public async Task Stop_RejectsLaterBlocks()
    {
        var source = new PushAudioSource();
        await using var capture = new AudioCapture(source, new AudioBlockQueue(2));
        capture.PttGate = true;
        await capture.StartAsync(CancellationToken.None);
        await capture.StopAsync(CancellationToken.None);

        Assert.IsFalse(capture.IsRunning);
        Assert.IsFalse(source.Push(Block(1)));
    }

    private static AudioBlock Block(int marker) =>
        new(ReadOnlyMemory<float>.Empty, marker, DateTimeOffset.UnixEpoch);
}
