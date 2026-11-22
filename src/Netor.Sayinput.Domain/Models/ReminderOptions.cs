namespace Netor.Sayinput.Domain.Models;

/// <summary>提醒配置，对应 07 §2.2 的 reminder 对象。</summary>
public sealed record ReminderOptions
{
    public int IdleSeconds { get; init; } = 60;
}
