namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>首次使用便携目录时，只复制旧版配置及历史，保留两侧已有文件。</summary>
public static class LegacyDataMigrator
{
    public static int CopyIfNeeded(string legacyDirectory, string dataDirectory)
    {
        if (!File.Exists(Path.Combine(legacyDirectory, "config.json")) ||
            File.Exists(Path.Combine(dataDirectory, "config.json"))) return 0;

        int failures = 0;
        try
        {
            if (IsLink(legacyDirectory) || IsLink(Directory.CreateDirectory(dataDirectory).FullName)) return 1;
            foreach (string name in new[] { "terms.txt", "hotwords.json", "reminders.json", "reminders_log.jsonl", "providers", "history", "config.json" })
            {
                CopyEntry(Path.Combine(legacyDirectory, name), Path.Combine(dataDirectory, name), name is "history" or "providers");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures++; }
        return failures;

        void CopyEntry(string source, string target, bool allowDirectory)
        {
            try
            {
                if (!File.Exists(source) && !Directory.Exists(source)) return;
                if (IsLink(source) || new FileInfo(target).LinkTarget is not null) return;
                if (!Directory.Exists(source))
                {
                    if (!File.Exists(target)) CopyFile(source, target);
                    return;
                }
                if (!allowDirectory) return;
                Directory.CreateDirectory(target);
                foreach (var child in Directory.EnumerateFileSystemEntries(source))
                    CopyEntry(child, Path.Combine(target, Path.GetFileName(child)), true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures++; }
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void CopyFile(string source, string target)
    {
        var staging = Path.Combine(Path.GetDirectoryName(target)!, $".migration-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, staging);
            File.Move(staging, target, overwrite: false);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
