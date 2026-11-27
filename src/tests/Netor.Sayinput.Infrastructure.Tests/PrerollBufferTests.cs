using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// PTT 预录。样本是常数振幅，不是真实语音，也不打开设备。
/// </summary>
[TestClass]
public sealed class PrerollBufferTests
{
    [TestMethod]
    public void Write_WhenOverCapacity_KeepsNewestInOrder()
    {
        var buffer = new PrerollRingBuffer(4);

        buffer.Write([1f, 2f, 3f]);
        buffer.Write([4f, 5f, 6f]);

        CollectionAssert.AreEqual(new[] { 3f, 4f, 5f, 6f }, buffer.Snapshot().ToArray());
    }

    [TestMethod]
    public void Snapshot_AfterLaterWrite_StaysUnchanged()
    {
        var buffer = new PrerollRingBuffer(4);
        buffer.Write([1f, 2f]);

        var first = buffer.Snapshot().ToArray();
        buffer.Write([3f, 4f, 5f]);

        CollectionAssert.AreEqual(new[] { 1f, 2f }, first);
        CollectionAssert.AreEqual(new[] { 2f, 3f, 4f, 5f }, buffer.Snapshot().ToArray());
    }

    [TestMethod]
    public void Clear_DropsRetainedSamples()
    {
        var buffer = new PrerollRingBuffer(4);
        buffer.Write([1f]);

        buffer.Clear();
        buffer.Write([]);

        Assert.AreEqual(0, buffer.Snapshot().Length);
    }

    [TestMethod]
    public void Write_WhenCapacityZero_StaysEmpty()
    {
        var buffer = new PrerollRingBuffer(0);

        buffer.Write([1f, 2f]);

        Assert.AreEqual(0, buffer.Snapshot().Length);
    }

    [TestMethod]
    public void SampleCapacity_Default300Milliseconds_Is4800At16Khz()
    {
        Assert.AreEqual(4_800, PrerollRingBuffer.SampleCapacity(16_000, 300));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PrerollRingBuffer(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PrerollRingBuffer.SampleCapacity(0, 300));
    }

    [TestMethod]
    public async Task Press_PrependsPrerollThenFeedsSegment()
    {
        const int rate = 16_000;
        var capacity = PrerollRingBuffer.SampleCapacity(rate, 300);
        var preroll = new PrerollRingBuffer(capacity);
        var source = new PushAudioSource();
        var queue = new AudioBlockQueue(8);
        await using var capture = new AudioCapture(source, queue, deviceId: null, preroll);
        await capture.StartAsync(CancellationToken.None);

        var pressedAt = new DateTimeOffset(2026, 11, 28, 0, 0, 1, TimeSpan.Zero);
        Assert.IsFalse(source.Push(Block(Filled(capacity, 0.2f), rate, pressedAt.AddMilliseconds(-300))));
        Assert.AreEqual(0, capture.Queue.Count);

        capture.PttGate = true;
        var liveCount = rate / 10;
        Assert.IsTrue(source.Push(Block(Filled(liveCount, 0.5f), rate, pressedAt)));

        Assert.IsTrue(queue.TryRead(out var head));
        Assert.IsTrue(queue.TryRead(out var live));
        Assert.IsFalse(queue.TryRead(out _));
        Assert.AreEqual(capacity, head.Samples.Length);
        Assert.AreEqual(0.2f, head.Samples.Span[0]);
        Assert.AreEqual(0.2f, head.Samples.Span[^1]);
        Assert.AreEqual(pressedAt - TimeSpan.FromSeconds(capacity / (double)rate), head.CapturedAt);
        Assert.AreEqual(liveCount, live.Samples.Length);
        Assert.AreEqual(0.5f, live.Samples.Span[0]);

        using var segmenter = new SpeechSegmenter(
            new AudioOptions(),
            new PttOptions(),
            new RmsVoiceActivity(new AudioOptions().SilenceRms));
        Assert.IsNull(segmenter.Accept(head.Samples.Span, rate));
        Assert.IsNull(segmenter.Accept(live.Samples.Span, rate));
        var segment = segmenter.Accept(new float[rate], rate);

        Assert.IsNotNull(segment);
        Assert.AreEqual(capacity + liveCount, segment.Samples.Length);
        Assert.AreEqual(0.2f, segment.Samples.Span[0]);
        Assert.AreEqual(0.5f, segment.Samples.Span[capacity]);
        Assert.AreEqual(0.5f, segment.Samples.Span[^1]);

    }

    [TestMethod]
    public async Task SecondPress_KeepsOnlyAudioCapturedWhileGateClosed()
    {
        var preroll = new PrerollRingBuffer(4);
        var source = new PushAudioSource();
        var queue = new AudioBlockQueue(8);
        await using var capture = new AudioCapture(source, queue, deviceId: null, preroll);
        await capture.StartAsync(CancellationToken.None);
        capture.PttGate = true;

        Assert.IsTrue(source.Push(Block([0.9f], 16_000, DateTimeOffset.UnixEpoch)));
        Drain(queue);

        capture.PttGate = false;
        Assert.IsFalse(source.Push(Block([0.3f, 0.3f], 16_000, DateTimeOffset.UnixEpoch)));
        capture.PttGate = true;
        Assert.IsTrue(source.Push(Block([0.4f], 16_000, DateTimeOffset.UnixEpoch)));

        Assert.IsTrue(queue.TryRead(out var head));
        Assert.IsTrue(queue.TryRead(out var live));
        CollectionAssert.AreEqual(new[] { 0.3f, 0.3f }, head.Samples.ToArray());
        CollectionAssert.AreEqual(new[] { 0.4f }, live.Samples.ToArray());
    }

    [TestMethod]
    public async Task KeywordSpotting_DoesNotPrependSamplesAlreadyQueued()
    {
        var preroll = new PrerollRingBuffer(4);
        var source = new PushAudioSource();
        var queue = new AudioBlockQueue(8);
        await using var capture = new AudioCapture(source, queue, deviceId: null, preroll);
        capture.KeywordSpottingEnabled = true;
        await capture.StartAsync(CancellationToken.None);

        Assert.IsTrue(source.Push(Block([0.2f, 0.2f], 16_000, DateTimeOffset.UnixEpoch)));
        capture.PttGate = true;
        Assert.IsTrue(source.Push(Block([0.5f], 16_000, DateTimeOffset.UnixEpoch)));

        Assert.IsTrue(queue.TryRead(out var first));
        Assert.IsTrue(queue.TryRead(out var second));
        Assert.IsFalse(queue.TryRead(out _));
        CollectionAssert.AreEqual(new[] { 0.2f, 0.2f }, first.Samples.ToArray());
        CollectionAssert.AreEqual(new[] { 0.5f }, second.Samples.ToArray());
    }

    private static AudioBlock Block(float[] samples, int sampleRate, DateTimeOffset capturedAt) =>
        new(samples, sampleRate, capturedAt);

    private static float[] Filled(int length, float value) => Enumerable.Repeat(value, length).ToArray();

    private static void Drain(AudioBlockQueue queue)
    {
        while (queue.TryRead(out _))
        {
        }
    }
}
