namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 用户数据目录（config.json、logs、history、audio 等的所在地）的解析。
/// 默认随程序目录迁移；显式指定 SAYINPUT_USER_DATA 时使用独立目录。
/// </summary>
public static class UserDataLocation
{
    public const string EnvironmentVariable = "SAYINPUT_USER_DATA";
    public const string PortableDataDirectoryName = "data";

    /// <summary>解析用户数据目录。空值或空白一律回默认值，避免把空串当路径。</summary>
    public static string Resolve(string? configured, string defaultDirectory)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return defaultDirectory;
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim()));
    }

    /// <summary>解析当前进程生效的数据目录。</summary>
    public static string Current(string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);

        return Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable),
            Path.Combine(Path.GetFullPath(installDirectory), PortableDataDirectoryName));
    }

    public static string Current() => Current(AppContext.BaseDirectory);
}
