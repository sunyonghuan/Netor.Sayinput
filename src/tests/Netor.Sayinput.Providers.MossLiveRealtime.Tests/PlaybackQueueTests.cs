using Netor.Sayinput.Providers.MossLiveRealtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// PlaybackQueue&lt;T&gt;（有界待播队列）的纯逻辑单元测试：
/// 入队顺序、满队丢最旧、打断清队计丢、代次一致性、重置归零、非法容量与打断取出剩余帧。
/// 不依赖音频设备与网络，可在单元测试层直接运行。
/// </summary>
[TestClass]
public sealed class PlaybackQueueTests
{
    /// <summary>未超容量时按入队顺序出队，内容与代次一致，无丢弃。</summary>
    [TestMethod]
    public void Enqueue_UnderCapacity_DequeuesInOrder()
    {
        var queue = new PlaybackQueue<byte[]>(capacity: 10);
        var frames = new byte[][] { [1, 2], [3, 4], [5, 6] };
        foreach (var pcm in frames)
        {
            queue.Enqueue(pcm);
        }

        Assert.AreEqual(3, queue.Count);
        foreach (var pcm in frames)
        {
            Assert.IsTrue(queue.TryDequeue(out var frame));
            CollectionAssert.AreEqual(pcm, frame.Payload);
            Assert.AreEqual(0L, frame.Generation);
        }

        // 取空后队列为 0，且全程无丢弃。
        Assert.IsFalse(queue.TryDequeue(out _));
        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(0L, queue.OutputDropped);
    }

    /// <summary>超容量入队丢最旧：capacity=3 入 5 帧，剩后 3 帧，丢弃 2。</summary>
    [TestMethod]
    public void Enqueue_OverCapacity_DropsOldest()
    {
        var queue = new PlaybackQueue<byte[]>(capacity: 3);
        for (byte i = 1; i <= 5; i++)
        {
            queue.Enqueue([i]);
        }

        Assert.AreEqual(3, queue.Count);
        Assert.AreEqual(2L, queue.OutputDropped);

        // 队首应为第 3 帧（第 1、2 帧被挤掉）。
        Assert.IsTrue(queue.TryDequeue(out var first));
        CollectionAssert.AreEqual(new byte[] { 3 }, first.Payload);
    }

    /// <summary>Invalidate：代次加一、清空队列并把剩余帧计入丢弃，出队返回 false。</summary>
    [TestMethod]
    public void Invalidate_IncrementsGeneration_ClearsQueue_CountsDropped()
    {
        var queue = new PlaybackQueue<byte[]>();
        for (byte i = 1; i <= 4; i++)
        {
            queue.Enqueue([i]);
        }

        queue.Invalidate();

        Assert.AreEqual(1L, queue.CurrentGeneration);
        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(4L, queue.OutputDropped);
        Assert.IsFalse(queue.TryDequeue(out var frame));
        Assert.IsNull(frame.Payload);
    }

    /// <summary>
    /// 打断后新入队帧属于新代次并可正常出队。
    /// 说明：Invalidate 会清空队列，无法构造「旧代次残帧」，
    /// 故本用例验证 Invalidate 后入队帧的 Generation 等于 CurrentGeneration。
    /// </summary>
    [TestMethod]
    public void TryDequeue_SkipsStaleGeneration()
    {
        var queue = new PlaybackQueue<byte[]>();
        queue.Enqueue([1]);

        queue.Invalidate(); // 代次 0 → 1，旧帧作废。
        Assert.AreEqual(1L, queue.CurrentGeneration);

        queue.Enqueue([9]); // 新代次帧。
        Assert.IsTrue(queue.TryDequeue(out var frame));
        CollectionAssert.AreEqual(new byte[] { 9 }, frame.Payload);
        Assert.AreEqual(queue.CurrentGeneration, frame.Generation);

        // 队空：仅 Invalidate 清队计入 1 次丢弃，新帧出队不再增加。
        Assert.IsFalse(queue.TryDequeue(out _));
        Assert.AreEqual(1L, queue.OutputDropped);
    }

    /// <summary>Reset：丢弃计数归零、清空队列、代次递增，之后入队出队恢复正常。</summary>
    [TestMethod]
    public void Reset_ZeroesDroppedAndClearsQueue()
    {
        var queue = new PlaybackQueue<byte[]>();
        for (byte i = 1; i <= 3; i++)
        {
            queue.Enqueue([i]);
        }

        queue.Invalidate();
        Assert.AreEqual(3L, queue.OutputDropped);

        queue.Reset();

        Assert.AreEqual(0L, queue.OutputDropped);
        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(2L, queue.CurrentGeneration); // Invalidate 与 Reset 各加一。

        // 重置后功能正常：新帧按新代次入队并可取出。
        queue.Enqueue([7]);
        Assert.IsTrue(queue.TryDequeue(out var frame));
        CollectionAssert.AreEqual(new byte[] { 7 }, frame.Payload);
        Assert.AreEqual(2L, frame.Generation);
        Assert.AreEqual(0L, queue.OutputDropped);
    }

    /// <summary>非法容量（0 与负数）构造时抛 ArgumentOutOfRangeException。</summary>
    [TestMethod]
    public void Constructor_InvalidCapacity_Throws()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlaybackQueue<byte[]>(capacity: 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlaybackQueue<byte[]>(capacity: -1));
    }

    /// <summary>
    /// InvalidateAndDrain：按入队顺序返回全部剩余帧（含已出队部分之后的帧），
    /// 剩余帧数计入 OutputDropped，代次加一。
    /// </summary>
    [TestMethod]
    public void InvalidateAndDrain_ReturnsAllRemainingFrames_CountsDropped()
    {
        var queue = new PlaybackQueue<byte[]>();
        for (byte i = 1; i <= 5; i++)
        {
            queue.Enqueue([i]);
        }

        // 先正常播掉第 1 帧，剩余 4 帧应全部被 drain 取出。
        Assert.IsTrue(queue.TryDequeue(out var played));
        CollectionAssert.AreEqual(new byte[] { 1 }, played.Payload);

        var drained = queue.InvalidateAndDrain();

        Assert.AreEqual(4, drained.Count);
        for (var i = 0; i < drained.Count; i++)
        {
            CollectionAssert.AreEqual(new byte[] { (byte)(i + 2) }, drained[i].Payload);
            Assert.AreEqual(0L, drained[i].Generation); // 均为打断前的旧代次帧。
        }

        Assert.AreEqual(1L, queue.CurrentGeneration);
        Assert.AreEqual(4L, queue.OutputDropped); // 仅剩余 4 帧计丢，已播帧不计。
    }

    /// <summary>
    /// InvalidateAndDrain 后队空、代次递增；旧代次在途帧出队被丢弃，新代次帧正常出队。
    /// </summary>
    [TestMethod]
    public void InvalidateAndDrain_EmptiesQueue_StaleFramesDroppedOnDequeue()
    {
        var queue = new PlaybackQueue<byte[]>();
        queue.Enqueue([1]);
        queue.Enqueue([2]);

        var drained = queue.InvalidateAndDrain();
        Assert.AreEqual(2, drained.Count);
        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(1L, queue.CurrentGeneration);
        Assert.AreEqual(2L, queue.OutputDropped);

        // drain 后队空，出队返回 false。
        Assert.IsFalse(queue.TryDequeue(out var empty));
        Assert.IsNull(empty.Payload);

        // 新代次帧正常入队出队；drain 已清队，无旧代次残帧可再丢弃。
        queue.Enqueue([9]);
        Assert.IsTrue(queue.TryDequeue(out var frame));
        CollectionAssert.AreEqual(new byte[] { 9 }, frame.Payload);
        Assert.AreEqual(1L, frame.Generation);
        Assert.AreEqual(2L, queue.OutputDropped); // 新帧出队不增加丢弃计数。

        // 空队再次 drain：返回空列表，代次仍递增，丢弃计数不变。
        var emptyDrain = queue.InvalidateAndDrain();
        Assert.AreEqual(0, emptyDrain.Count);
        Assert.AreEqual(2L, queue.CurrentGeneration);
        Assert.AreEqual(2L, queue.OutputDropped);
    }
}