using System.Globalization;
using System.Text.Json;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 把提醒模型的 JSON 收成动作。容忍前后废话和代码围栏。
/// 不调用模型，也不改存储。
/// </summary>
public static class ReminderTurnParser
{
    public const string FallbackReply = "抱歉，我没太听懂，请再说一遍。";

    public const int MaxTextLength = 500;

    public static bool TryParse(
        string? raw,
        IReadOnlyList<Reminder> existing,
        out ReminderTurnResult result)
    {
        result = new ReminderTurnResult(FallbackReply, []);
        var json = ExtractObject(raw);
        if (json is null)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var reply = ReadString(document.RootElement, "say")
                ?? ReadString(document.RootElement, "reply")
                ?? string.Empty;
            var actions = ReadActions(document.RootElement, existing);
            result = new ReminderTurnResult(reply.Trim(), actions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IReadOnlyList<ReminderAction> ReadActions(
        JsonElement root,
        IReadOnlyList<Reminder> existing)
    {
        if (!root.TryGetProperty("actions", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var actions = new List<ReminderAction>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            switch (Normalize(ReadString(item, "op")))
            {
                case "add" when TryCreate(item, out var created):
                    actions.Add(new CreateReminderAction(created));
                    break;
                case "update" when TryUpdate(item, existing, out var updated):
                    actions.Add(new UpdateReminderAction(updated));
                    break;
                case "delete" when TryDelete(item, existing, out var id):
                    actions.Add(new DeleteReminderAction(id));
                    break;
                case "list":
                    actions.Add(new ListReminderAction());
                    break;
            }
        }

        return actions;
    }

    private static bool TryCreate(JsonElement item, out Reminder reminder)
    {
        reminder = null!;
        var text = Clean(ReadString(item, "text"));
        if (text is null || !TryReadTime(item, out var fireAt))
        {
            return false;
        }

        reminder = new Reminder
        {
            Id = Guid.NewGuid(),
            Text = text,
            FireAt = fireAt,
            NagIntervalSeconds = 60,
        };
        return true;
    }

    private static bool TryUpdate(
        JsonElement item,
        IReadOnlyList<Reminder> existing,
        out Reminder reminder)
    {
        reminder = null!;
        if (!TryGuid(item, out var id))
        {
            return false;
        }

        var current = existing.FirstOrDefault(candidate => candidate.Id == id);
        if (current is null)
        {
            return false;
        }

        var text = Clean(ReadString(item, "text")) ?? current.Text;
        var fireAt = TryReadTime(item, out var parsed) ? parsed : current.FireAt;
        if (text == current.Text && fireAt == current.FireAt)
        {
            return false;
        }

        reminder = current with
        {
            Text = text,
            FireAt = fireAt,
            IsAcknowledged = fireAt == current.FireAt && current.IsAcknowledged,
        };
        return true;
    }

    private static bool TryReadTime(JsonElement item, out DateTimeOffset fireAt)
    {
        var text = ReadString(item, "fireAt") ?? ReadString(item, "due");
        if (string.IsNullOrWhiteSpace(text))
        {
            fireAt = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces,
            out fireAt);
    }

    private static bool TryDelete(JsonElement item, IReadOnlyList<Reminder> existing, out Guid id)
    {
        if (!TryGuid(item, out id))
        {
            return false;
        }

        foreach (var candidate in existing)
        {
            if (candidate.Id == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGuid(JsonElement item, out Guid id)
    {
        var text = ReadString(item, "id");
        return Guid.TryParse(text, out id) && id != Guid.Empty;
    }

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.Length <= MaxTextLength ? trimmed : trimmed[..MaxTextLength];
    }

    private static string? Normalize(string? operation) => operation?.Trim().ToLowerInvariant() switch
    {
        "add" or "create" => "add",
        "update" => "update",
        "delete" or "remove" => "delete",
        "list" or "query" => "list",
        _ => null,
    };

    private static string? ReadString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static string? ExtractObject(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var start = -1;
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var index = 0; index < raw.Length; index++)
        {
            var character = raw[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (character == '\\')
                {
                    escaped = true;
                    continue;
                }

                if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
                continue;
            }

            if (character == '{')
            {
                if (depth == 0)
                {
                    start = index;
                }

                depth++;
                continue;
            }

            if (character != '}' || depth == 0)
            {
                continue;
            }

            depth--;
            if (depth == 0 && start >= 0)
            {
                return raw[start..(index + 1)];
            }
        }

        return null;
    }
}
