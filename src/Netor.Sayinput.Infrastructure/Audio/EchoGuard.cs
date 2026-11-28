using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 播报期输入抑制。自然结束后保留尾音保护；被打断则立即恢复（FR-AUDIO-08、FR-PTT-14、03 §13.2）。
/// 不写日志、不做磁盘访问。
/// </summary>
public sealed class EchoGuard : IEchoGuard
{
    private readonly object _gate = new();
    private readonly TimeSpan _tail;
    private int _playing;
    private long _mutedUntilTicks = DateTimeOffset.MinValue.UtcTicks;

    public EchoGuard()
        : this(new AudioOptions().EchoTailSeconds)
    {
    }

    public EchoGuard(double echoTailSeconds)
    {
        if (double.IsNaN(echoTailSeconds) || double.IsInfinity(echoTailSeconds) || echoTailSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(echoTailSeconds), "尾音保护时长不能为负。");

        var milliseconds = echoTailSeconds * 1000d;
        if (milliseconds > TimeSpan.MaxValue.TotalMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(echoTailSeconds), "尾音保护时长超出范围。");

        _tail = TimeSpan.FromMilliseconds(milliseconds);
    }

    public bool IsMuted => IsMutedAt(DateTimeOffset.UtcNow);

    public event EventHandler<bool>? MuteChanged;

    public void BeginPlayback()
    {
        var changed = false;
        lock (_gate)
        {
            changed = !IsMutedUnsafe(DateTimeOffset.UtcNow);
            _playing = 1;
            _mutedUntilTicks = DateTimeOffset.MaxValue.UtcTicks;
        }

        if (changed)
            MuteChanged?.Invoke(this, true);
    }

    public void EndPlayback(DateTimeOffset endedAt)
    {
        var changed = false;
        var muted = false;
        lock (_gate)
        {
            if (_playing == 0)
                return;

            _playing = 0;
            var until = endedAt + _tail;
            _mutedUntilTicks = until.UtcTicks;
            muted = endedAt.UtcTicks < _mutedUntilTicks;
            changed = !muted;
        }

        if (changed)
            MuteChanged?.Invoke(this, muted);
    }

    public void CancelPlayback()
    {
        var changed = false;
        lock (_gate)
        {
            // 用「是否处于播报期或尾音期」判定，而不是看当前挂钟是否还静音。
            // 尾音期以采集时刻的 tick 表示，与挂钟无关；用挂钟判断会随系统时间推进而漏发事件。
            changed = _playing != 0 || _mutedUntilTicks > DateTimeOffset.MinValue.UtcTicks;
            _playing = 0;
            _mutedUntilTicks = DateTimeOffset.MinValue.UtcTicks;
        }

        if (changed)
            MuteChanged?.Invoke(this, false);
    }

    public bool IsMutedAt(DateTimeOffset instant)
    {
        lock (_gate)
            return IsMutedUnsafe(instant);
    }

    private bool IsMutedUnsafe(DateTimeOffset instant) =>
        _playing != 0 || instant.UtcTicks < _mutedUntilTicks;
}
