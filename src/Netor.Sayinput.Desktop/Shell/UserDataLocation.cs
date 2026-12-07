namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 用户数据目录（config.json、logs、history、audio 等的所在地）的解析。
/// <para>
/// 默认是 <c>%LOCALAPPDATA%/Sayinput</c>（Linux 为 <c>~/.local/share/Sayinput</c>）。
/// 环境变量 <c>SAYINPUT_USER_DATA</c> 可覆盖，用途有两个：
/// 一是解压发行包做真机验证时，必须能用一份干净的数据目录跑首启，
/// 否则种子配置被既有 config.json 挡住，验证不出「线上卷首启就是线上模式」；
/// 二是排障时把数据目录指到别处，不动用户的真实配置。
/// </para>
/// <para>
/// 与 <see cref="X11DecorationPolicy"/> 同一套约定：环境变量只作用于本进程。
/// </para>
/// </summary>
public static class UserDataLocation
{
    public const string EnvironmentVariable = "SAYINPUT_USER_DATA";

    /// <summary>解析用户数据目录。空值或空白一律回默认值，避免把空串当路径。</summary>
    public static string Resolve(string? configured, string defaultDirectory)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return defaultDirectory;
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim()));
    }

    /// <summary>当前进程生效的用户数据目录。</summary>
    public static string Current() => Resolve(
        Environment.GetEnvironmentVariable(EnvironmentVariable),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sayinput"));
}
