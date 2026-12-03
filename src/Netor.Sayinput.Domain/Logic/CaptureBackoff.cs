namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 采集重启的退避策略（FR-AUDIO-09）。设备不可用时若每秒重试一次，
/// 只会把同一行错误刷满日志、并让 CPU 空转；这里按倍数递增，收到音频块即复位。
/// 纯逻辑，不读时钟：调用方传入「距离上次重启过去了多久」，便于单元测试。
/// </summary>
public sealed class CaptureBackoff
{
    /// <summary>首次失败后的等待。</summary>
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(1);

    /// <summary>上限。设备被插回来时最多等这么久就会被重新尝试。</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private TimeSpan _delay = InitialDelay;

    /// <summary>连续失败次数，收到音频块后归零。</summary>
    public int Failures { get; private set; }

    /// <summary>下一次重试前需要等待的时间。</summary>
    public TimeSpan Delay => _delay;

    /// <summary>按当前退避判定是否已经可以再试。</summary>
    public bool IsReady(TimeSpan sinceLastAttempt) => sinceLastAttempt >= _delay;

    /// <summary>记一次失败并返回下一次的重试间隔（1s、2s、4s……最多 30s）。</summary>
    public TimeSpan RecordFailure()
    {
        Failures++;
        var next = InitialDelay.TotalSeconds * Math.Pow(2, Math.Min(Failures - 1, 8));
        _delay = next >= MaxDelay.TotalSeconds ? MaxDelay : TimeSpan.FromSeconds(next);
        return _delay;
    }

    /// <summary>采集正常出块后回到初始状态。</summary>
    public void RecordSuccess()
    {
        Failures = 0;
        _delay = InitialDelay;
    }
}
