namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>一轮提醒解析的回复，以及真正能执行的动作。</summary>
public sealed record ReminderTurnResult(
    string Reply,
    IReadOnlyList<ReminderAction> Actions);

/// <summary>提醒解析动作。模型输出的增删改在这里收成强类型。</summary>
public abstract record ReminderAction;

/// <summary>新建一条提醒。</summary>
public sealed record CreateReminderAction(Reminder Reminder) : ReminderAction;

/// <summary>按标识修改一条已有提醒。</summary>
public sealed record UpdateReminderAction(Reminder Reminder) : ReminderAction;

/// <summary>按标识删除一条提醒。</summary>
public sealed record DeleteReminderAction(Guid Id) : ReminderAction;

/// <summary>只查询，不改存储。</summary>
public sealed record ListReminderAction : ReminderAction;
