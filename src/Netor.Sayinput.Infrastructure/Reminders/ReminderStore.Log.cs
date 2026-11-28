using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
namespace Netor.Sayinput.Infrastructure.Reminders;

internal sealed partial class ReminderStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private void AppendLog(string action, Reminder reminder) => AppendLog(new ReminderLogEntry
    {
        T = _time.GetLocalNow(),
        Action = action,
        Id = reminder.Id,
        Text = reminder.Text,
        FireAt = reminder.FireAt,
    });

    private void AppendLog(ReminderLogEntry entry)
    {
        try
        {
            var path = LogPath;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllText(path, JsonSerializer.Serialize(entry, ReminderStoreJson.Log.ReminderLogEntry) + "\n", Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("提醒流水写入失败");
        }
    }

    private string StorePath => _paths.ResolveUserData(_settings.Current.Paths.RemindersFile);

    private string LogPath
    {
        get
        {
            var directory = Path.GetDirectoryName(StorePath);
            return Path.Combine(string.IsNullOrEmpty(directory) ? _paths.ResolveUserData(".") : directory, "reminders_log.jsonl");
        }
    }

    private static ReminderStoreItem ToItem(Reminder reminder) => new()
    {
        Id = reminder.Id,
        Text = reminder.Text,
        FireAt = reminder.FireAt,
        IsAcknowledged = reminder.IsAcknowledged,
        NagIntervalSeconds = reminder.NagIntervalSeconds,
        NagCount = reminder.NagCount,
    };

    private static bool IsDue(Reminder reminder, DateTimeOffset now) =>
        !reminder.IsAcknowledged && reminder.FireAt <= now;

    private static int Interval(int seconds) => seconds < 1 ? 60 : seconds;

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.Length <= ReminderTurnParser.MaxTextLength
            ? trimmed
            : trimmed[..ReminderTurnParser.MaxTextLength];
    }
}
