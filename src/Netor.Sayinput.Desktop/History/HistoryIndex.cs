namespace Netor.Sayinput.Desktop.History;

/// <summary>只列出历史目录里的文件名，不读取识别正文。</summary>
public static class HistoryIndex
{
    public static IReadOnlyList<string> List(string historyDirectory)
    {
        if (string.IsNullOrWhiteSpace(historyDirectory) || !Directory.Exists(historyDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(historyDirectory)
            .Select(Path.GetFileName)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .OrderByDescending(static name => name, StringComparer.Ordinal)
            .Take(200)
            .ToArray();
    }
}
