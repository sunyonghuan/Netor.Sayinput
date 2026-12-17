namespace Netor.Sayinput.Providers.QwenRealtime.Tests;

/// <summary>
/// PlaybackPlan（播放容量规划）的纯逻辑单元测试（10-G3 §3.2）：
/// 非法入参一律返回 0、容量充足时整批提交、超容量时按设备剩余帧切片、
/// 结果恒为偶数字节且不超过容量折算上限、奇数字节向下取偶，
/// 以及源字节到设备帧数的采样率折算。
/// 不依赖音频设备、不启动子进程、不访问网络，可在单元测试层直接运行。
/// </summary>
[TestClass]
public sealed class PlaybackPlanTests
{
    /// <summary>输入为 0 字节时无可提交音频，返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroInputBytes_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.PlanSlice(inputBytes: 0, remainingFrames: 100000, frameBytes: 2, rate: 48000));
    }

    /// <summary>负数输入字节视为非法，返回 0。</summary>
    [TestMethod]
    public void PlanSlice_NegativeInputBytes_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.PlanSlice(inputBytes: -2, remainingFrames: 100000, frameBytes: 2, rate: 48000));
    }

    /// <summary>设备剩余帧为 0（缓冲已满）时无可用容量，返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroRemainingFrames_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 0, frameBytes: 2, rate: 48000));
    }

    /// <summary>设备每帧字节数为 0 视为非法，返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroFrameBytes_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100000, frameBytes: 0, rate: 48000));
    }

    /// <summary>设备采样率为 0 无法折算容量，返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroRate_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100000, frameBytes: 2, rate: 0));
    }

    /// <summary>设备缓冲容量充足时整批提交，返回输入字节数 1000。</summary>
    [TestMethod]
    public void PlanSlice_CapacitySufficient_ReturnsWholeInput()
    {
        Assert.AreEqual(1000, PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100000, frameBytes: 2, rate: 48000));
    }

    /// <summary>输入远超设备容量时切片提交：返回正数且不超过输入字节数，不整批丢弃。</summary>
    [TestMethod]
    public void PlanSlice_InputExceedsCapacity_ReturnsPositiveSliceWithinInput()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48000);

        Assert.IsGreaterThan(0, slice);
        Assert.IsLessThanOrEqualTo(4752, slice);
    }

    /// <summary>返回值恒为偶数字节（整帧 S16LE）：容量充足与超容量切片两种路径均满足。</summary>
    [TestMethod]
    public void PlanSlice_AlwaysReturnsEvenBytes()
    {
        var wholeInput = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100000, frameBytes: 2, rate: 48000);
        var sliced = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48000);

        Assert.AreEqual(0, wholeInput % 2);
        Assert.AreEqual(0, sliced % 2);
    }

    /// <summary>切片不超过容量折算上限：480 帧 × 24000/48000 × 2 字节 = 480 字节。</summary>
    [TestMethod]
    public void PlanSlice_DoesNotExceedCapacityLimit()
    {
        var capacityLimitBytes = 480 * 24000 / 48000 * 2;
        var slice = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48000);

        Assert.IsLessThanOrEqualTo(capacityLimitBytes, slice);
        Assert.AreEqual(480, slice);
    }

    /// <summary>奇数字节向下取偶：1001 字节在同采样率下取整帧，返回 1000。</summary>
    [TestMethod]
    public void PlanSlice_OddInputBytes_RoundsDownToEven()
    {
        Assert.AreEqual(1000, PlaybackPlan.PlanSlice(inputBytes: 1001, remainingFrames: 100000, frameBytes: 2, rate: 24000));
    }

    /// <summary>源字节为 0 时无需提交，设备帧数返回 0。</summary>
    [TestMethod]
    public void ToDeviceFrames_ZeroSourceBytes_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.ToDeviceFrames(sourceBytes: 0, rate: 24000));
    }

    /// <summary>设备采样率为 0 无法折算帧数，返回 0。</summary>
    [TestMethod]
    public void ToDeviceFrames_ZeroRate_ReturnsZero()
    {
        Assert.AreEqual(0, PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 0));
    }

    /// <summary>设备采样率与源同为 24000 Hz 时帧数不变：960 字节 → 480 帧。</summary>
    [TestMethod]
    public void ToDeviceFrames_SameRate_KeepsFrameCount()
    {
        Assert.AreEqual(480, PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 24000));
    }

    /// <summary>设备采样率 48000 Hz 为源的两倍：960 字节 → 960 帧。</summary>
    [TestMethod]
    public void ToDeviceFrames_DoubleRate_DoublesFrameCount()
    {
        Assert.AreEqual(960, PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 48000));
    }

    /// <summary>单帧源音频（2 字节）在 24000 Hz 下折算为 1 个设备帧。</summary>
    [TestMethod]
    public void ToDeviceFrames_SingleSourceFrame_ReturnsOne()
    {
        Assert.AreEqual(1, PlaybackPlan.ToDeviceFrames(sourceBytes: 2, rate: 24000));
    }

    /// <summary>尚未等待过：应继续等待，不立即丢弃本块剩余音频。</summary>
    [TestMethod]
    public void ShouldWaitForBufferSpace_NotYetWaited_ReturnsTrue()
    {
        Assert.IsTrue(PlaybackPlan.ShouldWaitForBufferSpace(waitedMs: 0), "首次遇到缓冲不足应等待重试，而不是立即丢弃");
    }

    /// <summary>等待未达上限：应继续等待（缓冲不足时短暂等待后重试）。</summary>
    [TestMethod]
    public void ShouldWaitForBufferSpace_BelowTimeout_ReturnsTrue()
    {
        Assert.IsTrue(PlaybackPlan.ShouldWaitForBufferSpace(waitedMs: 250), "未超时不应放弃");
    }

    /// <summary>恰达超时上限：应放弃，保证不会无限阻塞。</summary>
    [TestMethod]
    public void ShouldWaitForBufferSpace_AtTimeout_ReturnsFalse()
    {
        Assert.IsFalse(PlaybackPlan.ShouldWaitForBufferSpace(waitedMs: PlaybackPlan.BufferStarvationTimeoutMs), "达到超时上限必须放弃");
    }

    /// <summary>超过超时上限：应放弃剩余部分。</summary>
    [TestMethod]
    public void ShouldWaitForBufferSpace_AboveTimeout_ReturnsFalse()
    {
        Assert.IsFalse(PlaybackPlan.ShouldWaitForBufferSpace(waitedMs: PlaybackPlan.BufferStarvationTimeoutMs + 1));
    }

    /// <summary>
    /// 逐次重试累积到超时：模拟每轮等待一个重试间隔，断言在达到上限前始终可等待、
    /// 达到上限后停止，验证等待次数有界（不会无界阻塞）。
    /// </summary>
    [TestMethod]
    public void ShouldWaitForBufferSpace_AccumulatedRetries_TerminateAtTimeout()
    {
        var waitedMs = 0L;
        var retries = 0;
        while (PlaybackPlan.ShouldWaitForBufferSpace(waitedMs))
        {
            retries++;
            waitedMs += PlaybackPlan.BufferStarvationRetryDelayMs;
            Assert.IsTrue(retries <= PlaybackPlan.BufferStarvationTimeoutMs / PlaybackPlan.BufferStarvationRetryDelayMs + 1,
                "等待次数必须有界");
        }

        Assert.IsTrue(waitedMs >= PlaybackPlan.BufferStarvationTimeoutMs, "应累积到超时上限才停止");
    }
}
