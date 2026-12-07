namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 发行版变体标识。同一份 AOT 二进制按打包内容分成不同卷，靠安装目录的
/// <c>edition.json</c> 区分，不靠「某个目录在不在」推断——隐式判定会让本地版用户
/// 手滑删掉 <c>runtimes/</c> 之后被静默当成线上版（08 §发布分卷）。
/// </summary>
public static class EditionNames
{
    /// <summary>本地版：带本地推理运行时，默认进程内转写 + 本地整理。</summary>
    public const string Local = "local";

    /// <summary>线上版：不带本地推理运行时，默认语音供应商转写 + 线上整理。</summary>
    public const string Online = "online";

    /// <summary>把配置里可能出现的空串或未知值收敛成已知变体。</summary>
    public static string Normalize(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return Local;
        }

        if (trimmed.Equals(Online, StringComparison.OrdinalIgnoreCase))
        {
            return Online;
        }

        return Local;
    }

    /// <summary>人类可读名称，写日志与设置页用。</summary>
    public static string Display(string edition) =>
        Normalize(edition) == Online ? "线上版" : "本地版";
}

/// <summary>
/// 安装目录下 <c>edition.json</c> 的内容：发行版标识 + 首启配置种子。
/// <para>
/// 种子只在用户数据目录还没有 <c>config.json</c> 时生效，写盘一次后即为用户配置，
/// 之后升级、重装都不会覆盖。这样「线上包首启是线上配置、本地包首启是本地配置」
/// 不需要两份二进制，也不需要改 JSON 序列化路径（07 §2.2.1）。
/// </para>
/// <para>
/// 缺键全部有默认值：文件损坏或被删时退回本地版默认，不影响启动。
/// </para>
/// </summary>
public sealed record EditionProfile
{
    /// <summary>发行版变体，取值见 <see cref="EditionNames"/>。</summary>
    public string Edition { get; init; } = EditionNames.Local;

    /// <summary>后缀名，写日志用。例如「本地版」「线上版」「本地轻量版」。</summary>
    public string DisplayName { get; init; } = "本地版";

    /// <summary>首启配置。字段语义与 config.json 完全一致，只是不带用户痕迹。</summary>
    public AppOptions Options { get; init; } = new();

    /// <summary>规范化后的变体标识。</summary>
    public string NormalizedEdition => EditionNames.Normalize(Edition);
}
