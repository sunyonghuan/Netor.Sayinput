namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>提醒的增删改查、解析与到点检查（04 §2.7）。催办循环不在这里。</summary>
public interface IReminderService
{
    /// <summary>当前全部提醒。返回副本，调用方改它不影响存储。</summary>
    IReadOnlyList<Reminder> All { get; }

    /// <summary>新增一条。标识为空、正文为空或标识已存在时抛出。</summary>
    Task AddAsync(Reminder reminder, CancellationToken ct);

    /// <summary>按标识删除。没有这条时直接返回。</summary>
    Task RemoveAsync(Guid id, CancellationToken ct);

    /// <summary>按标识替换。没有这条或正文为空时直接返回。时间变了会重新允许到点。</summary>
    Task UpdateAsync(Reminder reminder, CancellationToken ct);

    /// <summary>
    /// 把一句自然语言交给提醒解析。引擎未就绪、输出不是 JSON 或写入失败时不改已有提醒。
    /// </summary>
    Task<ReminderTurnResult> ParseTurnAsync(
        string text,
        IReadOnlyList<ChatMessage> history,
        CancellationToken ct);

    /// <summary>到点且尚未确认的提醒。只查询，不触发事件。</summary>
    IReadOnlyList<Reminder> Due(DateTimeOffset now);

    /// <summary>
    /// 供调度器调用。每条新到点的提醒在本进程里只触发一次 <see cref="Due2"/>。
    /// 确认、删除或改时间之后，可以再次触发。
    /// </summary>
    Task CheckDueAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>到点。方法名已经是 Due，所以事件沿用 04 的 Due2。</summary>
    event EventHandler<Reminder>? Due2;
}
