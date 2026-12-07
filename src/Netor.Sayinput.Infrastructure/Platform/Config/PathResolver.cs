namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 路径解析（07 §3.2）：相对路径按基准目录展开，支持环境变量与绝对路径。
/// 安装目录基准用于模型与提示词。用户数据基准用于 reminders、history、audio、logs。
/// 术语表的相对路径由热词加载器选择基准。
/// </summary>
public sealed class PathResolver
{
    private readonly string _installDirectory;
    private readonly string _userDataDirectory;

    public PathResolver(string installDirectory, string userDataDirectory)
    {
        _installDirectory = Path.GetFullPath(installDirectory);
        _userDataDirectory = Path.GetFullPath(userDataDirectory);
    }

    /// <summary>安装目录基准（只读）。判断本地推理运行时是否随包时要用。</summary>
    public string InstallDirectory => _installDirectory;

    /// <summary>用户数据目录基准（可写）。</summary>
    public string UserDataDirectory => _userDataDirectory;


    /// <summary>相对安装目录解析（模型、提示词、术语表）。</summary>
    public string ResolveInstall(string path) => Resolve(path, _installDirectory);

    /// <summary>相对用户数据目录解析（reminders、history、audio、logs）。</summary>
    public string ResolveUserData(string path) => Resolve(path, _userDataDirectory);

    /// <summary>解析唤醒模型目录，兼容发布包中的 models/kws-model 布局。</summary>
    public string ResolveWakeModel(string path)
    {
        var configured = ResolveInstall(path);
        if (Directory.Exists(configured) || Path.IsPathRooted(Environment.ExpandEnvironmentVariables(path)))
        {
            return configured;
        }

        var packaged = ResolveInstall(Path.Combine("models", path));
        return Directory.Exists(packaged) ? packaged : configured;
    }

    private static string Resolve(string path, string baseDirectory)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path);

        // 展开后仍为相对路径，则拼到基准目录。
        if (Path.IsPathRooted(expanded))
        {
            return Path.GetFullPath(expanded);
        }

        return Path.GetFullPath(Path.Combine(baseDirectory, expanded));
    }
}
