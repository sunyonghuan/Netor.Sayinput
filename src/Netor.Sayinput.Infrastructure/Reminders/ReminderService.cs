using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Reminders;

/// <summary>
/// 提醒存储与解析。文件损坏时按空表继续，不在启动时覆盖原文件。
/// 解析失败不改已有提醒。本类不播报，也不做催办循环。
/// </summary>
public sealed class ReminderService : IReminderService
{
    private readonly IPolishEngine _polish;
    private readonly ILogger? _logger;
    private readonly TimeProvider _time;
    private readonly ReminderStore _store;

    public ReminderService(
        IAppSettings settings,
        PathResolver paths,
        IPolishEngine polish,
        ILogger<ReminderService>? logger = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(polish);
        _polish = polish;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _store = new ReminderStore(settings, paths, logger, _time);
    }

    public IReadOnlyList<Reminder> All => _store.All;

    public event EventHandler<Reminder>? Due2;

    public Task AddAsync(Reminder reminder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _store.Add(reminder);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _store.Remove(id);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Reminder reminder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _store.Update(reminder);
        return Task.CompletedTask;
    }

    public async Task<ReminderTurnResult> ParseTurnAsync(
        string text,
        IReadOnlyList<ChatMessage> history,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ReminderTurnResult(string.Empty, []);
        }

        if (!_polish.IsAvailable)
        {
            return new ReminderTurnResult("提醒功能还没准备好，请稍后再说。", []);
        }

        string raw;
        try
        {
            raw = await _polish.ReminderChatAsync(BuildMessages(text, history), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            _logger?.LogWarning("提醒解析失败");
            return new ReminderTurnResult(ReminderTurnParser.FallbackReply, []);
        }

        if (!ReminderTurnParser.TryParse(raw, _store.All, out var parsed))
        {
            _logger?.LogWarning("提醒解析没有返回可用结果");
            return parsed;
        }

        return _store.Apply(parsed);
    }

    public IReadOnlyList<Reminder> Due(DateTimeOffset now) => _store.Due(now);

    public Task CheckDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        foreach (var reminder in _store.TakeFresh(now))
        {
            ct.ThrowIfCancellationRequested();
            Due2?.Invoke(this, reminder);
            _store.MarkAnnounced(reminder, now);
        }

        return Task.CompletedTask;
    }

    private List<ChatMessage> BuildMessages(string text, IReadOnlyList<ChatMessage>? history)
    {
        var messages = new List<ChatMessage>
        {
            new("system", ReminderPrompt.Build(_time.GetLocalNow(), _store.All)),
        };
        if (history is not null)
        {
            messages.AddRange(history.Where(message => !string.IsNullOrWhiteSpace(message.Content)));
        }

        messages.Add(new ChatMessage("user", text.Trim()));
        return messages;
    }
}
