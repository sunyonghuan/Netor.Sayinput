namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 回声抑制门控。播报期间静音麦克风输入（04 §2.3、03 §13.2）。
/// 不合成、不播放。
/// </summary>
public interface IEchoGuard
{
    /// <summary>当前是否应丢弃麦克风输入。</summary>
    bool IsMuted { get; }

    /// <summary>播报开始，立即进入静音期。</summary>
    void BeginPlayback();

    /// <summary>播报自然结束。尾音从 endedAt 起算。</summary>
    void EndPlayback(DateTimeOffset endedAt);

    /// <summary>播报被打断，立即恢复输入。不保留尾音保护。</summary>
    void CancelPlayback();

    /// <summary>按给定时刻判断是否仍应静音。尾音到期后返回 false。</summary>
    bool IsMutedAt(DateTimeOffset instant);

    /// <summary>门控状态变化。参数为变化后的静音值。</summary>
    event EventHandler<bool>? MuteChanged;
}
