using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 采集重启退避（FR-AUDIO-09）。原实现每秒重试一次，设备拔掉时会刷出
/// 每秒一条的 ERROR；这里固定住「递增 + 上限 + 恢复归零」三条行为。
/// </summary>
[TestClass]
public sealed class CaptureBackoffTests
{
    [TestMethod]
    public void 首次失败后等一秒再重试()
    {
        var backoff = new CaptureBackoff();

        var delay = backoff.RecordFailure();

        Assert.AreEqual(TimeSpan.FromSeconds(1), delay);
        Assert.AreEqual(1, backoff.Failures);
        Assert.IsFalse(backoff.IsReady(TimeSpan.FromMilliseconds(999)));
        Assert.IsTrue(backoff.IsReady(TimeSpan.FromSeconds(1)));
    }

    [TestMethod]
    public void 连续失败时间隔翻倍()
    {
        var backoff = new CaptureBackoff();

        Assert.AreEqual(TimeSpan.FromSeconds(1), backoff.RecordFailure());
        Assert.AreEqual(TimeSpan.FromSeconds(2), backoff.RecordFailure());
        Assert.AreEqual(TimeSpan.FromSeconds(4), backoff.RecordFailure());
        Assert.AreEqual(TimeSpan.FromSeconds(8), backoff.RecordFailure());
    }

    [TestMethod]
    public void 间隔不超过上限()
    {
        var backoff = new CaptureBackoff();

        for (var i = 0; i < 40; i++)
        {
            backoff.RecordFailure();
        }

        Assert.AreEqual(CaptureBackoff.MaxDelay, backoff.Delay);
    }

    [TestMethod]
    public void 收到音频块后恢复初始间隔()
    {
        var backoff = new CaptureBackoff();
        backoff.RecordFailure();
        backoff.RecordFailure();

        backoff.RecordSuccess();

        Assert.AreEqual(0, backoff.Failures);
        Assert.AreEqual(CaptureBackoff.InitialDelay, backoff.Delay);
    }
}
