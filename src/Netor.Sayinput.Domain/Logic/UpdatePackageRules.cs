namespace Netor.Sayinput.Domain.Logic;

/// <summary>更新包里哪些相对路径允许覆盖安装目录。模型目录和更新目录本身一律跳过。</summary>
public static class UpdatePackageRules
{
    public static string Normalize(string entry)
    {
        var value = (entry ?? "").Replace('\\', '/').Trim();
        while (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        return value.TrimStart('/');
    }

    public static bool IsSafeEntry(string entry)
    {
        var value = Normalize(entry);
        if (value.Length == 0 || value.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = value.Split('/');
        if (Array.Exists(parts, part => part == ".."))
        {
            return false;
        }

        return !parts[0].Equals("models", StringComparison.OrdinalIgnoreCase)
            && !parts[0].Equals("updates", StringComparison.OrdinalIgnoreCase);
    }
}
