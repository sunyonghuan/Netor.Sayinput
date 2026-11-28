using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Reminders;

/// <summary>提醒文件的内存副本。写入失败时回滚这次修改，并保留原来的文件。</summary>
internal sealed partial class ReminderStore
{
    private readonly IAppSettings _settings;
    private readonly PathResolver _paths;
    private readonly ILogger? _logger;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<Reminder> _items = [];
    private readonly HashSet<Guid> _announced = [];
    private string? _loadedPath;

    public ReminderStore(IAppSettings settings, PathResolver paths, ILogger? logger, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(time);
        _settings = settings;
        _paths = paths;
        _logger = logger;
        _time = time;
    }

    public IReadOnlyList<Reminder> All
    {
        get
        {
            lock (_gate)
            {
                EnsureLoaded();
                return [.. _items];
            }
        }
    }

    public void Add(Reminder reminder)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        var text = Clean(reminder.Text) ?? throw new ArgumentException("提醒正文不能为空。", nameof(reminder));
        if (reminder.Id == Guid.Empty)
        {
            throw new ArgumentException("提醒标识不能为空。", nameof(reminder));
        }

        lock (_gate)
        {
            EnsureLoaded();
            if (_items.Any(item => item.Id == reminder.Id))
            {
                throw new InvalidOperationException("提醒标识已存在。");
            }

            var stored = reminder with { Text = text, NagIntervalSeconds = Interval(reminder.NagIntervalSeconds) };
            _items.Add(stored);
            if (!TrySave())
            {
                _items.RemoveAt(_items.Count - 1);
                throw new IOException("提醒写入失败。");
            }

            AppendLog("create", stored);
        }
    }

    public void Remove(Guid id)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var index = _items.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return;
            }

            var removed = _items[index];
            _items.RemoveAt(index);
            if (!TrySave())
            {
                _items.Insert(index, removed);
                throw new IOException("提醒写入失败。");
            }

            _announced.Remove(id);
            AppendLog("delete", removed);
        }
    }

    public void Update(Reminder reminder)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        var text = Clean(reminder.Text);
        lock (_gate)
        {
            EnsureLoaded();
            var index = _items.FindIndex(item => item.Id == reminder.Id);
            if (index < 0 || text is null)
            {
                return;
            }

            var previous = _items[index];
            var stored = previous with
            {
                Text = text,
                FireAt = reminder.FireAt,
                IsAcknowledged = reminder.FireAt == previous.FireAt && reminder.IsAcknowledged,
                NagIntervalSeconds = Interval(reminder.NagIntervalSeconds),
                NagCount = reminder.NagCount,
            };
            _items[index] = stored;
            if (!TrySave())
            {
                _items[index] = previous;
                throw new IOException("提醒写入失败。");
            }

            if (previous.FireAt != stored.FireAt || stored.IsAcknowledged)
            {
                _announced.Remove(stored.Id);
            }

            AppendLog("update", stored);
            if (!previous.IsAcknowledged && stored.IsAcknowledged)
            {
                AppendLog("ack", stored);
            }
        }
    }

    public ReminderTurnResult Apply(ReminderTurnResult parsed)
    {
        var applied = new List<ReminderAction>();
        lock (_gate)
        {
            EnsureLoaded();
            var backup = _items.ToList();
            var changed = false;
            foreach (var action in parsed.Actions)
            {
                if (!TryApply(action))
                {
                    continue;
                }

                applied.Add(action);
                changed |= action is not ListReminderAction;
            }

            if (!changed)
            {
                return new ReminderTurnResult(parsed.Reply, applied);
            }

            if (!TrySave())
            {
                _items.Clear();
                _items.AddRange(backup);
                _logger?.LogWarning("提醒写入失败，本轮解析没有保存");
                return new ReminderTurnResult(ReminderTurnParser.FallbackReply, []);
            }

            WriteAppliedLogs(backup, applied);
        }

        return new ReminderTurnResult(parsed.Reply, applied);
    }

    public IReadOnlyList<Reminder> Due(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return [.. _items.Where(item => IsDue(item, now))];
        }
    }

    public IReadOnlyList<Reminder> TakeFresh(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var due = _items.Where(item => IsDue(item, now)).Select(item => item.Id).ToHashSet();
            _announced.RemoveWhere(id => !due.Contains(id));
            return [.. _items.Where(item => due.Contains(item.Id) && !_announced.Contains(item.Id))];
        }
    }

    public void MarkAnnounced(Reminder reminder, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_items.Any(item => item.Id == reminder.Id && IsDue(item, now)))
            {
                _announced.Add(reminder.Id);
                AppendLog(new ReminderLogEntry { T = _time.GetLocalNow(), Action = "fire", Id = reminder.Id });
            }
        }
    }

    private bool TryApply(ReminderAction action)
    {
        switch (action)
        {
            case CreateReminderAction create:
                if (_items.Any(item => item.Text == create.Reminder.Text && item.FireAt == create.Reminder.FireAt))
                {
                    return false;
                }

                _items.Add(create.Reminder);
                return true;
            case UpdateReminderAction update:
                var index = _items.FindIndex(item => item.Id == update.Reminder.Id);
                if (index < 0)
                {
                    return false;
                }

                var previous = _items[index];
                _items[index] = update.Reminder;
                if (previous.FireAt != update.Reminder.FireAt || update.Reminder.IsAcknowledged)
                {
                    _announced.Remove(update.Reminder.Id);
                }

                return true;
            case DeleteReminderAction delete:
                var removed = _items.FindIndex(item => item.Id == delete.Id);
                if (removed < 0)
                {
                    return false;
                }

                _items.RemoveAt(removed);
                _announced.Remove(delete.Id);
                return true;
            case ListReminderAction:
                return true;
            default:
                return false;
        }
    }

    private void WriteAppliedLogs(List<Reminder> backup, IReadOnlyList<ReminderAction> applied)
    {
        foreach (var action in applied)
        {
            switch (action)
            {
                case CreateReminderAction create:
                    AppendLog("create", create.Reminder);
                    break;
                case UpdateReminderAction update:
                    AppendLog("update", update.Reminder);
                    break;
                case DeleteReminderAction delete:
                    var previous = backup.FirstOrDefault(item => item.Id == delete.Id);
                    if (previous is not null)
                    {
                        AppendLog("delete", previous);
                    }

                    break;
            }
        }
    }

    private void EnsureLoaded()
    {
        var path = StorePath;
        if (path == _loadedPath)
        {
            return;
        }

        _items.Clear();
        _announced.Clear();
        _loadedPath = path;
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var file = JsonSerializer.Deserialize(File.ReadAllText(path), ReminderStoreJson.Store.ReminderStoreFile);
            foreach (var item in file?.Items ?? [])
            {
                var text = Clean(item.Text);
                if (item.Id == Guid.Empty || text is null)
                {
                    continue;
                }

                _items.Add(new Reminder
                {
                    Id = item.Id,
                    Text = text,
                    FireAt = item.FireAt,
                    IsAcknowledged = item.IsAcknowledged,
                    NagIntervalSeconds = Interval(item.NagIntervalSeconds),
                    NagCount = item.NagCount,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("提醒文件读取失败，本轮按空表继续");
            _items.Clear();
        }
    }

    private bool TrySave()
    {
        try
        {
            var file = new ReminderStoreFile
            {
                Version = 1,
                Items = [.. _items.Select(ToItem)],
            };
            AtomicFileWriter.WriteAllText(StorePath, JsonSerializer.Serialize(file, ReminderStoreJson.Store.ReminderStoreFile));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("提醒写入失败");
            return false;
        }
    }

}
