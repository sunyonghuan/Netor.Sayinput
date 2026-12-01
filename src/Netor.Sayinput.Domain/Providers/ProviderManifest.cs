namespace Netor.Sayinput.Domain.Providers;

/// <summary>manifest 契约的固定常量与允许取值集合（05 §3、§6）。</summary>
public static class ProviderManifest
{
    /// <summary>manifest 文件名，固定，不可配置。</summary>
    public const string FileName = "manifest.json";

    /// <summary>主程序当前支持的最高 manifest 结构版本（05 §3.1）。</summary>
    public const int SupportedVersion = 1;

    /// <summary><c>id</c> 的取值规则（05 §3.1）。</summary>
    public const string IdPattern = "^[a-z0-9][a-z0-9-]{1,48}$";

    /// <summary><c>fields[].key</c> 的取值规则（05 §5.1）。</summary>
    public const string FieldKeyPattern = "^[a-zA-Z][a-zA-Z0-9]{0,49}$";

    /// <summary><c>commands[].name</c> 的取值规则（05 §6.1）。</summary>
    public const string CommandNamePattern = "^[a-z][a-z0-9-]{0,31}$";

    /// <summary>保留命令名：<c>serve</c> 是常驻模式入口，不得被 CLI 命令占用。</summary>
    public const string ReservedCommandName = "serve";

    /// <summary><c>commands[].timeoutMs</c> 的下限（05 §6.1）。</summary>
    public const int MinCommandTimeoutMs = 1000;

    /// <summary><c>commands[].timeoutMs</c> 的上限（05 §6.1）。</summary>
    public const int MaxCommandTimeoutMs = 1_800_000;

    /// <summary>首版允许的目标 RID，顺序即文档列举顺序，不读环境变量。</summary>
    public static IReadOnlyList<string> AllowedRids { get; } =
    [
        "win-x64",
        "osx-x64",
        "osx-arm64",
        "linux-x64",
        "linux-arm64",
    ];

    /// <summary><c>name</c> 的长度上限（05 §3.1）。</summary>
    public const int MaxNameLength = 32;

    /// <summary><c>description</c> 的长度上限（05 §3.1）。</summary>
    public const int MaxDescriptionLength = 120;

    /// <summary><c>fields[].label</c> 的长度上限（05 §5.1）。</summary>
    public const int MaxFieldLabelLength = 24;

    /// <summary><c>fields[].help</c> 的长度上限（05 §5.1）。</summary>
    public const int MaxFieldHelpLength = 120;

    /// <summary><c>commands[].label</c> 的长度上限（05 §6.1）。</summary>
    public const int MaxCommandLabelLength = 16;

    /// <summary><c>commands[].description</c> 的长度上限（05 §6.1）。</summary>
    public const int MaxCommandDescriptionLength = 120;

    /// <summary>判断 RID 是否在允许集合内，按序数比较，不做大小写折叠。</summary>
    public static bool IsAllowedRid(string? rid) =>
        rid is not null && AllowedRids.Contains(rid, StringComparer.Ordinal);
}
