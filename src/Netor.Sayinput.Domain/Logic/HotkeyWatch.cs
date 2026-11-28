namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 判断一次按住是否该强制结束。真正的松开事件由会话编排发出，这里只避免组合键一直占着。
/// </summary>
public static class HotkeyWatch
{
    public static bool ShouldForceEnd(bool active, DateTimeOffset pressedAt, DateTimeOffset now, TimeSpan maxHold)
    {
        if (!active)
        {
            return false;
        }

        if (maxHold < TimeSpan.FromSeconds(1))
        {
            maxHold = TimeSpan.FromSeconds(1);
        }

        return now - pressedAt >= maxHold;
    }
}
