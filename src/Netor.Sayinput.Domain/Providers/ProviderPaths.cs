namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 供应商相关目录（07 §4.7）：随程序发布的只读 <c>speechs/</c> 与用户数据目录下的
/// <c>providers/&lt;id&gt;/config.json</c>。
/// 之所以做成值对象而不是在各处拼路径，是为了让 DI 注册不依赖服务定位（AT-06）：
/// 目录在组合根解析一次，之后按构造注入。
/// </summary>
public sealed class ProviderPaths
{
    private ProviderPaths(string speechsRoot, string providersRoot)
    {
        SpeechsRoot = speechsRoot;
        ProvidersRoot = providersRoot;
    }

    /// <summary><c>speechs/</c> 绝对路径（随程序发布的只读目录）。</summary>
    public string SpeechsRoot { get; }

    /// <summary><c>&lt;用户数据目录&gt;/providers</c> 绝对路径（可写）。</summary>
    public string ProvidersRoot { get; }

    /// <summary>按发布目录与用户数据目录构造；两条路径都会归一化为绝对路径。</summary>
    public static ProviderPaths Create(string speechsRoot, string userDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(speechsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);

        return new ProviderPaths(
            Path.GetFullPath(speechsRoot),
            Path.Combine(Path.GetFullPath(userDataDirectory), "providers"));
    }
}
