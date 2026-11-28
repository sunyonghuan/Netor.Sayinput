using System.Text;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>提醒解析的系统提示。只列未确认的提醒，避免上下文越积越长。</summary>
public static class ReminderPrompt
{
    public const int MaxListed = 100;

    private static readonly string[] Weekdays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    public static string Build(DateTimeOffset now, IReadOnlyList<Reminder> reminders)
    {
        var local = now.ToLocalTime();
        var today = local.Date;
        var builder = new StringBuilder();
        builder.AppendLine("你是提醒助手。只输出一个 JSON 对象，不要输出其他文字。");
        builder.AppendLine("格式：{\"say\":\"要对用户说的话\",\"actions\":[]}");
        builder.AppendLine("actions 里的 op 只能是 add、update、delete、list。");
        builder.AppendLine("add 必须有 text 和 due。due 用本地时间，格式 yyyy-MM-ddTHH:mm:ss。");
        builder.AppendLine("update 和 delete 的 id 必须原样复制下面已有提醒的 id。");
        builder.AppendLine("没有要改的内容时，actions 用空数组。");
        builder.Append("现在是 ")
            .Append(local.ToString("yyyy-MM-dd HH:mm"))
            .Append(' ')
            .AppendLine(Weekdays[(int)local.DayOfWeek]);
        builder.Append("今天=").Append(today.ToString("yyyy-MM-dd"));
        builder.Append(" 明天=").Append(today.AddDays(1).ToString("yyyy-MM-dd"));
        builder.Append(" 后天=").AppendLine(today.AddDays(2).ToString("yyyy-MM-dd"));
        builder.AppendLine("现有提醒：");

        var listed = 0;
        foreach (var reminder in reminders.Where(item => !item.IsAcknowledged).OrderBy(item => item.FireAt))
        {
            if (listed == MaxListed)
            {
                break;
            }

            var due = reminder.FireAt.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss");
            builder.Append("{\"id\":\"").Append(reminder.Id.ToString("D"))
                .Append("\",\"text\":").Append(Quote(reminder.Text))
                .Append(",\"due\":\"").Append(due).AppendLine("\"}");
            listed++;
        }

        if (listed == 0)
        {
            builder.AppendLine("[]");
        }

        return builder.ToString().Trim();
    }

    private static string Quote(string text)
    {
        var builder = new StringBuilder(text.Length + 2);
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
