namespace Netor.Sayinput.Desktop.Shell;

/// <summary>自绘节拍。远程会话或连续三帧超过 8 毫秒时降到 33 毫秒，连续八帧恢复后回到 16 毫秒。</summary>
public readonly record struct FrameCadence(int IntervalMs, int SlowStreak, int FastStreak)
{
    public const int FastMs = 16;

    public const int SlowMs = 33;

    public static FrameCadence Full { get; } = new(FastMs, 0, 0);

    public FrameCadence Advance(bool remoteSession, double frameMs)
    {
        if (remoteSession)
        {
            return new FrameCadence(SlowMs, SlowStreak, 0);
        }

        if (frameMs > 8)
        {
            var slow = SlowStreak + 1;
            return new FrameCadence(slow >= 3 ? SlowMs : IntervalMs, slow, 0);
        }

        if (IntervalMs == SlowMs)
        {
            var fast = FastStreak + 1;
            return fast >= 8 ? Full : new FrameCadence(SlowMs, 0, fast);
        }

        return Full;
    }
}
