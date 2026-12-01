using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>一次 manifest 校验的输入。校验器不读文件、不碰 IO，全部由调用方准备好。</summary>
public sealed record ManifestValidationRequest
{
    /// <summary>目录名，须与 <c>id</c> 一致（规则 3）。</summary>
    public required string DirectoryName { get; init; }

    /// <summary>provider 目录绝对路径，用于规则 6 / 13 / 14 的路径与产物检查。</summary>
    public required string DirectoryPath { get; init; }

    /// <summary>当前平台 RID；null 表示无法映射，按「不支持当前系统」处理（规则 12）。</summary>
    public required string? CurrentRid { get; init; }

    /// <summary>其他 provider 已占用的 id，用于全局唯一性判定（规则 4）。</summary>
    public IReadOnlyCollection<string> ExistingIds { get; init; } = [];

    /// <summary>已解析的描述符；null 表示解析阶段就失败了（规则 1）。</summary>
    public ProviderDescriptor? Descriptor { get; init; }

    /// <summary>解析失败原因，仅在 <see cref="Descriptor"/> 为 null 时使用。</summary>
    public string? ReadError { get; init; }

    /// <summary>跳过产物存在性与 AOT 标记检查。供构建期一致性测试在无产物时使用。</summary>
    public bool SkipArtifactChecks { get; init; }
}
