using Netor.Sayinput.Providers.MossLiveRealtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// PlaybackPlan（播放容量规划）的纯逻辑单元测试（10-G3 §3.2）：
/// 非法入参返回 0、容量充足时整批提交、输入远超容量时按剩余帧切片而非整批丢弃、
/// 结果恒为整帧偶数字节、奇数字节向下取偶，以及源字节到设备帧数的采样率折算。
/// 纯计算，不依赖音频设备、不启动子进程、不访问网络。
/// </summary>
[TestClass]
public sealed class PlaybackPlanTests
{
    /// <summary>输入为 0 视为非法，PlanSlice 返回 0（无音可提交）。</summary>
    [TestMethod]
    public void PlanSlice_ZeroInputBytes_ReturnsZero()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 0, remainingFrames: 100_000, frameBytes: 2, rate: 48_000);

        Assert.AreEqual(0, slice);
    }

    /// <summary>负数输入视为非法，PlanSlice 返回 0，不返回负字节数。</summary>
    [TestMethod]
    public void PlanSlice_NegativeInputBytes_ReturnsZero()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: -1000, remainingFrames: 100_000, frameBytes: 2, rate: 48_000);

        Assert.AreEqual(0, slice);
    }

    /// <summary>设备剩余可用帧为 0 视为非法：无可写缓冲，PlanSlice 返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroRemainingFrames_ReturnsZero()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 0, frameBytes: 2, rate: 48_000);

        Assert.AreEqual(0, slice);
    }

    /// <summary>设备每帧字节为 0 视为非法（无法判断整帧边界），PlanSlice 返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroFrameBytes_ReturnsZero()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100_000, frameBytes: 0, rate: 48_000);

        Assert.AreEqual(0, slice);
    }

    /// <summary>设备采样率为 0 视为非法（无法折算源帧容量），PlanSlice 返回 0。</summary>
    [TestMethod]
    public void PlanSlice_ZeroRate_ReturnsZero()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100_000, frameBytes: 2, rate: 0);

        Assert.AreEqual(0, slice);
    }

    /// <summary>容量充足时整批提交：剩余帧折算容量远超输入，PlanSlice 原样返回全部输入字节。</summary>
    [TestMethod]
    public void PlanSlice_CapacitySufficient_ReturnsAllInputBytes()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100_000, frameBytes: 2, rate: 48_000);

        Assert.AreEqual(1000, slice);
    }

    /// <summary>
    /// 输入远超设备容量的最小真实复现：4752 字节下行音频 + 剩余 480 帧，
    /// 修复前会因「整批大于容量」被整批丢弃，修复后必须切出正数片段。
    /// </summary>
    [TestMethod]
    public void PlanSlice_InputExceedsCapacity_ReturnsPositivePartialSlice()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48_000);

        Assert.IsTrue(slice > 0, "远超容量时应切出正数片段，而不是整批丢弃");
        Assert.IsTrue(slice <= 4752, "切片不得超过可提交的输入字节数");
    }

    /// <summary>返回值恒为整帧偶数字节：容量充足与超容量两种路径均满足 % 2 == 0。</summary>
    [TestMethod]
    public void PlanSlice_ResultIsAlwaysEvenBytes()
    {
        var abundant = PlaybackPlan.PlanSlice(inputBytes: 1000, remainingFrames: 100_000, frameBytes: 2, rate: 48_000);
        var limited = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48_000);

        Assert.AreEqual(0, abundant % 2, "容量充足时返回值应为偶数字节（整帧 S16LE）");
        Assert.AreEqual(0, limited % 2, "超容量切片时返回值应为偶数字节（整帧 S16LE）");
    }

    /// <summary>
    /// 切片不超过设备容量折算上限：480 帧按 24000/48000 折算为 240 源帧，即 480 字节。
    /// </summary>
    [TestMethod]
    public void PlanSlice_DoesNotExceedCapacityConvertedLimit()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 4752, remainingFrames: 480, frameBytes: 2, rate: 48_000);
        var capacityLimit = 480 * 24_000 / 48_000 * 2; // 240 源帧 × 2 字节 = 480 字节。

        Assert.IsTrue(slice <= capacityLimit, $"切片 {slice} 不得超过容量折算上限 {capacityLimit}");
    }

    /// <summary>奇数字节输入向下取偶：1001 字节只能提交 500 整帧，返回 1000。</summary>
    [TestMethod]
    public void PlanSlice_OddInputBytes_RoundsDownToEven()
    {
        var slice = PlaybackPlan.PlanSlice(inputBytes: 1001, remainingFrames: 100_000, frameBytes: 2, rate: 24_000);

        Assert.AreEqual(1000, slice);
    }

    /// <summary>源字节为 0 视为非法，ToDeviceFrames 返回 0（不请求设备缓冲）。</summary>
    [TestMethod]
    public void ToDeviceFrames_ZeroSourceBytes_ReturnsZero()
    {
        var frames = PlaybackPlan.ToDeviceFrames(sourceBytes: 0, rate: 48_000);

        Assert.AreEqual(0, frames);
    }

    /// <summary>设备采样率为 0 视为非法（无法折算），ToDeviceFrames 返回 0。</summary>
    [TestMethod]
    public void ToDeviceFrames_ZeroRate_ReturnsZero()
    {
        var frames = PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 0);

        Assert.AreEqual(0, frames);
    }

    /// <summary>24kHz 设备与源采样率一致：960 字节（480 源帧）折算为 480 设备帧。</summary>
    [TestMethod]
    public void ToDeviceFrames_24kDevice_KeepsFrameCount()
    {
        var frames = PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 24_000);

        Assert.AreEqual(480, frames);
    }

    /// <summary>48kHz 设备按 2 倍重采样：960 字节（480 源帧）折算为 960 设备帧。</summary>
    [TestMethod]
    public void ToDeviceFrames_48kDevice_DoublesFrameCount()
    {
        var frames = PlaybackPlan.ToDeviceFrames(sourceBytes: 960, rate: 48_000);

        Assert.AreEqual(960, frames);
    }

    /// <summary>极小输入：2 字节恰为 1 源帧，24kHz 设备折算为 1 帧，不因取整丢成 0。</summary>
    [TestMethod]
    public void ToDeviceFrames_MinimalInput_ReturnsOneFrame()
    {
        var frames = PlaybackPlan.ToDeviceFrames(sourceBytes: 2, rate: 24_000);

        Assert.AreEqual(1, frames);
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
