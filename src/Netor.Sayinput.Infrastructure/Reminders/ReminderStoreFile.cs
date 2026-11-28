namespace Netor.Sayinput.Infrastructure.Reminders;

/// <summary>用户数据目录里的 reminders.json。只保存提醒本身，不保存屏幕或对话原文。</summary>
public sealed class ReminderStoreFile
{
    public int Version { get; set; } = 1;

    public List<ReminderStoreItem> Items { get; set; } = [];
}

/// <summary>一条提醒的落盘形状，对应 07 §4.3。</summary>
public sealed class ReminderStoreItem
{
    public Guid Id { get; set; }

    public string Text { get; set; } = string.Empty;

    public DateTimeOffset FireAt { get; set; }

    public bool IsAcknowledged { get; set; }

    public int NagIntervalSeconds { get; set; } = 60;

    public int NagCount { get; set; }
}

/// <summary>reminders_log.jsonl 的一行。空字段不写出。</summary>
public sealed class ReminderLogEntry
{
    public DateTimeOffset T { get; set; }

    public string Action { get; set; } = string.Empty;

    public Guid Id { get; set; }

    public string? Text { get; set; }

    public DateTimeOffset? FireAt { get; set; }
}
