using System.Reflection;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>用四段版本比较程序版本。带连字符的后缀忽略，无法解析的远端版本不当作更新。</summary>
public static class UpdateVersion
{
    public static string FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var version = assembly.GetName().Version;
        return version is null ? "0.0.0" : version.ToString(3);
    }

    public static bool IsNewer(string? current, string? remote)
    {
        if (!Version.TryParse(Normalize(remote), out var next))
        {
            return false;
        }

        if (!Version.TryParse(Normalize(current), out var now))
        {
            return true;
        }

        return next > now;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var trimmed = value.Trim();
        var end = trimmed.IndexOfAny(['-', '+']);
        return end < 0 ? trimmed : trimmed[..end];
    }
}
