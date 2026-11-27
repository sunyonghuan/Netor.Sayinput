using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class AudioBlockQueueTests
{
    [TestMethod]
    public void TryWrite_WhenFull_DropsOldestAndCounts()
    {
        var queue = new AudioBlockQueue(2);
        Assert.IsFalse(queue.TryWrite(Block(1)));
        Assert.IsFalse(queue.TryWrite(Block(2)));
        Assert.IsTrue(queue.TryWrite(Block(3)));

        Assert.AreEqual(2, queue.Count);
        Assert.AreEqual(1, queue.DroppedCount);
        Assert.IsTrue(queue.TryRead(out var first));
        Assert.AreEqual(2, first.SampleRate);
        Assert.IsTrue(queue.TryRead(out var second));
        Assert.AreEqual(3, second.SampleRate);
        Assert.IsFalse(queue.TryRead(out _));
    }

    [TestMethod]
    public void Clear_RemovesBlocks_ButKeepsDropCount()
    {
        var queue = new AudioBlockQueue(1);
        queue.TryWrite(Block(1));
        queue.TryWrite(Block(2));

        queue.Clear();

        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(1, queue.DroppedCount);
        Assert.IsFalse(queue.TryRead(out _));
    }

    [TestMethod]
    public void Constructor_RejectsNonPositiveCapacity()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AudioBlockQueue(0));
    }

    private static AudioBlock Block(int marker) =>
        new(ReadOnlyMemory<float>.Empty, marker, DateTimeOffset.UnixEpoch);
}
