using System.Text.Json;

namespace Netor.Sayinput.Desktop.History;

/// <summary>读取 history/typed-YYYY-MM-DD.jsonl，按天分组。坏行跳过，不抛给界面。</summary>
public static class HistoryIndex
{
    public static IReadOnlyList<string> List(string historyDirectory) =>
        Load(historyDirectory, "").Select(static day => day.Date).ToArray();

    public static IReadOnlyList<HistoryDay> Load(string historyDirectory, string query)
    {
        if (string.IsNullOrWhiteSpace(historyDirectory) || !Directory.Exists(historyDirectory))
        {
            return [];
        }

        var needle = query.Trim();
        var days = new List<HistoryDay>();
        foreach (var file in Directory.EnumerateFiles(historyDirectory, "typed-*.jsonl").OrderByDescending(static path => path, StringComparer.Ordinal))
        {
            var date = DateOf(file);
            var records = new List<HistoryRecord>();
            foreach (var line in File.ReadLines(file))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                HistoryRecord? record;
                try
                {
                    record = JsonSerializer.Deserialize(line, HistoryJsonContext.Default.HistoryRecord);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (record is null || !Matches(record, needle))
                {
                    continue;
                }

                records.Add(record);
            }

            if (records.Count > 0)
            {
                days.Add(new HistoryDay { Date = date, Records = records });
            }
        }

        return days;
    }

    private static bool Matches(HistoryRecord record, string needle) =>
        needle.Length == 0
        || record.Text.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || record.Mode.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string DateOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        const string prefix = "typed-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length
            ? name[prefix.Length..]
            : name;
    }
}
