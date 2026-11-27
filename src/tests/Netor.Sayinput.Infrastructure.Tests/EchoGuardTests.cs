using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 回声门控。用块上的采集时刻判断，不打开设备，也不真实等待。
/// </summary>
[TestClass]
public sealed class EchoGuardTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void BeginPlayback_MutesUntilCancelled()
    {
        var guard = new EchoGuard(0.4);
        var changes = new List<bool>();
        guard.MuteChanged += (_, muted) => changes.Add(muted);

        guard.BeginPlayback();
        guard.BeginPlayback();

        Assert.IsTrue(guard.IsMutedAt(Start));
        Assert.IsTrue(guard.IsMutedAt(DateTimeOffset.MaxValue));
        CollectionAssert.AreEqual(new[] { true }, changes);
    }

    [TestMethod]
    public void EndPlayback_KeepsTailThenOpens()
    {
        var guard = new EchoGuard(0.4);
        var changes = new List<bool>();
        guard.MuteChanged += (_, muted) => changes.Add(muted);
        guard.BeginPlayback();

        guard.EndPlayback(Start);

        Assert.IsTrue(guard.IsMutedAt(Start));
        Assert.IsTrue(guard.IsMutedAt(Start.AddMilliseconds(399)));
        Assert.IsFalse(guard.IsMutedAt(Start.AddMilliseconds(400)));
        CollectionAssert.AreEqual(new[] { true }, changes);
    }

    [TestMethod]
    public void EndPlayback_WhenTailZero_OpensImmediately()
    {
        var guard = new EchoGuard(0);
        var changes = new List<bool>();
        guard.MuteChanged += (_, muted) => changes.Add(muted);
        guard.BeginPlayback();

        guard.EndPlayback(Start);

        Assert.IsFalse(guard.IsMutedAt(Start));
        CollectionAssert.AreEqual(new[] { true, false }, changes);
    }

    [TestMethod]
    public void CancelPlayback_OpensWithoutTail()
    {
        var guard = new EchoGuard(0.4);
        var changes = new List<bool>();
        guard.MuteChanged += (_, muted) => changes.Add(muted);
        guard.BeginPlayback();
        guard.EndPlayback(Start);

        guard.CancelPlayback();

        Assert.IsFalse(guard.IsMutedAt(Start));
        CollectionAssert.AreEqual(new[] { true, false }, changes);
    }

    [TestMethod]
    public void EndPlayback_WithoutBegin_DoesNothing()
    {
        var guard = new EchoGuard(0.4);
        var raised = false;
        guard.MuteChanged += (_, _) => raised = true;

        guard.EndPlayback(Start);

        Assert.IsFalse(raised);
        Assert.IsFalse(guard.IsMutedAt(Start));
    }

    [TestMethod]
    public void Constructor_RejectsNegativeTail()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new EchoGuard(-0.1));
        Assert.AreEqual(0.4, new AudioOptions().EchoTailSeconds);
    }

    [TestMethod]
    public async Task Accept_WhileMuted_DropsBlockAndKeepsPreroll()
    {
        var guard = new EchoGuard(0.4);
        var preroll = new PrerollRingBuffer(4);
        var source = new PushAudioSource();
        var queue = new AudioBlockQueue(4);
        await using var capture = new AudioCapture(source, queue, deviceId: null, preroll, guard);
        await capture.StartAsync(CancellationToken.None);
        capture.PttGate = true;
        guard.BeginPlayback();

        Assert.IsFalse(source.Push(Block([0.8f], Start)));
        guard.EndPlayback(Start);
        Assert.IsFalse(source.Push(Block([0.7f], Start.AddMilliseconds(100))));
        Assert.IsTrue(source.Push(Block([0.2f], Start.AddMilliseconds(400))));

        Assert.AreEqual(0, preroll.Snapshot().Length);
        Assert.IsTrue(queue.TryRead(out var live));
        Assert.IsFalse(queue.TryRead(out _));
        CollectionAssert.AreEqual(new[] { 0.2f }, live.Samples.ToArray());
    }

    [TestMethod]
    public async Task Cancel_AllowsNextBlockImmediately()
    {
        var guard = new EchoGuard(0.4);
        var source = new PushAudioSource();
        var queue = new AudioBlockQueue(4);
        await using var capture = new AudioCapture(source, queue, deviceId: null, preroll: null, guard);
        capture.KeywordSpottingEnabled = true;
        await capture.StartAsync(CancellationToken.None);
        guard.BeginPlayback();

        Assert.IsFalse(source.Push(Block([0.9f], Start)));
        guard.CancelPlayback();
        Assert.IsTrue(source.Push(Block([0.3f], Start)));

        Assert.IsTrue(queue.TryRead(out var live));
        CollectionAssert.AreEqual(new[] { 0.3f }, live.Samples.ToArray());
    }

    [TestMethod]
    public async Task ClosedGate_WritesPrerollOnlyAfterTail()
    {
        var guard = new EchoGuard(0.4);
        var preroll = new PrerollRingBuffer(4);
        var source = new PushAudioSource();
        await using var capture = new AudioCapture(source, new AudioBlockQueue(4), deviceId: null, preroll, guard);
        await capture.StartAsync(CancellationToken.None);
        guard.BeginPlayback();
        guard.EndPlayback(Start);

        Assert.IsFalse(source.Push(Block([0.6f], Start.AddMilliseconds(200))));
        Assert.IsFalse(source.Push(Block([0.1f, 0.1f], Start.AddMilliseconds(400))));

        Assert.AreEqual(0, capture.Queue.Count);
        CollectionAssert.AreEqual(new[] { 0.1f, 0.1f }, preroll.Snapshot().ToArray());
    }

    private static AudioBlock Block(float[] samples, DateTimeOffset capturedAt) =>
        new(samples, 16_000, capturedAt);
}
