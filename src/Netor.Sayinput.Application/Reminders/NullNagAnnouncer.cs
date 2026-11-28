using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Reminders;

/// <summary>不播音的催办出口。测试和尚未接线的场景用它。正式桌面走播报队列。</summary>
public sealed class NullNagAnnouncer : INagAnnouncer
{
    public static readonly NullNagAnnouncer Instance = new();

    public void Announce(string phrase)
    {
    }
}
